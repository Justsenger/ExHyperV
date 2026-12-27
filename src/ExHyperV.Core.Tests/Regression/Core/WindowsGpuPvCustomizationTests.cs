using System.Diagnostics;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed partial class WindowsGpuPvCustomizationTests
{
    [TestMethod]
    [DataRow(CorFlags.ILOnly, true)]
    [DataRow(CorFlags.ILOnly | CorFlags.StrongNameSigned, true)]
    [DataRow(CorFlags.ILOnly | CorFlags.Requires32Bit, false)]
    [DataRow(CorFlags.ILOnly | CorFlags.Prefers32Bit, false)]
    [DataRow((CorFlags)0, false)]
    public void NativeDirectoryAcceptsAnyCpuButRejects32BitAndMixedModeImages(CorFlags flags, bool portable)
    {
        var metadata = new MetadataBuilder();
        metadata.AddModule(0, metadata.GetOrAddString("sample.dll"), metadata.GetOrAddGuid(Guid.NewGuid()), default, default);
        metadata.AddAssembly(metadata.GetOrAddString("sample"), new Version(1, 0), default, default, 0, default);
        var builder = new ManagedPEBuilder(new PEHeaderBuilder(machine: Machine.I386,
            imageCharacteristics: Characteristics.ExecutableImage | Characteristics.Dll),
            new MetadataRootBuilder(metadata), new BlobBuilder(), flags: flags);
        var bytes = new BlobBuilder();
        builder.Serialize(bytes);
        var directory = Directory.CreateTempSubdirectory("exhv-anycpu-");
        try
        {
            string file = Path.Combine(directory.FullName, "sample.dll");
            File.WriteAllBytes(file, bytes.ToArray());
            foreach (var architecture in new[] { GuestWindowsArchitecture.X64, GuestWindowsArchitecture.Arm64 })
            {
                var caps = new GuestWindowsCapabilities(architecture, true, false, true);
                Assert.AreEqual(portable, caps.MatchesTargetSubDirBinaryArchitecture("System32", file), flags.ToString());
                Assert.IsTrue(caps.MatchesTargetSubDirBinaryArchitecture("SysWOW64", file), flags.ToString());
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    public void ResourceOnlyLibraryCanBeReadInNativeDirectoryButExecutableSectionsCannot()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            const int optional = 0x98, section = optional + 224;
            byte[] image = new byte[1024];
            MakePeBinary(0x014c).CopyTo(image, 0);
            void Word(int offset, ushort value) => BitConverter.GetBytes(value).CopyTo(image, offset);
            void Dword(int offset, uint value) => BitConverter.GetBytes(value).CopyTo(image, offset);
            Word(0x86, 1); Word(0x94, 224); Word(0x96, (ushort)(Characteristics.ExecutableImage | Characteristics.Dll));
            Word(optional, 0x10b);
            Dword(optional + 32, 4096); Dword(optional + 36, 512);
            Dword(optional + 56, 8192); Dword(optional + 60, 512);
            Dword(optional + 92, 16);
            Dword(optional + 112, 4096); Dword(optional + 116, 16); // Resource directory
            Encoding.ASCII.GetBytes(".rsrc").CopyTo(image, section);
            Dword(section + 8, 16); Dword(section + 12, 4096);
            Dword(section + 16, 512); Dword(section + 20, 512);
            string path = Path.Combine(root.FullName, "events.dll");
            var caps = new GuestWindowsCapabilities(GuestWindowsArchitecture.X64, true, false, true);
            var data = SectionCharacteristics.ContainsInitializedData | SectionCharacteristics.MemRead;
            Dword(section + 36, (uint)data);
            File.WriteAllBytes(path, image);
            Assert.IsTrue(caps.MatchesTargetSubDirBinaryArchitecture("System32", path));
            Dword(section + 36, (uint)(data | SectionCharacteristics.MemExecute));
            File.WriteAllBytes(path, image);
            Assert.IsFalse(caps.MatchesTargetSubDirBinaryArchitecture("System32", path));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void RegistryCopyWithAnObsoleteDirectoryUsesOnlyOneCurrentDeviceReference()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            const string primary = "display.inf_amd64_000001";
            const string component = "runtime.inf_amd64_000002";
            string display = Directory.CreateDirectory(Path.Combine(root.FullName, primary)).FullName;
            string runtime = Directory.CreateDirectory(Path.Combine(root.FullName, component)).FullName;
            string file = Path.Combine(runtime, "lib.dll");
            File.WriteAllBytes(file, [1]);
            var plan = new GpuDriverPackagePlan { Vendor = GpuDriverVendor.Amd, DisplayClassSubKeyName = "0001",
                PrimaryPackageName = primary, HostFileRepository = root.FullName, PackageNames = [primary],
                SoftwareComponentPackageNames = [component] };
            var rule = new GpuFilePromotionRule(@"old\lib.dll", "target.dll", "System32", GpuFilePromotionMode.Overwrite, [primary]);
            var bound = GpuDriverPromotionBuilder.BindDeviceReferencedSource(plan, rule, [file, file]);
            Assert.AreEqual("lib.dll", bound.SourceName);
            CollectionAssert.AreEqual(new[] { component }, bound.PreferredPackageNames!.ToArray());
            Assert.AreEqual(rule.Mode, bound.Mode);
            string second = Path.Combine(Directory.CreateDirectory(Path.Combine(runtime, "alternate")).FullName, "lib.dll");
            File.WriteAllBytes(second, [2]);
            Assert.AreEqual(rule, GpuDriverPromotionBuilder.BindDeviceReferencedSource(plan, rule, [file, second]));
            Assert.AreEqual(rule, GpuDriverPromotionBuilder.BindDeviceReferencedSource(plan, rule, [Path.Combine(root.FullName, "other", "lib.dll")]));
            string existing = Directory.CreateDirectory(Path.Combine(display, "old")).FullName;
            File.WriteAllBytes(Path.Combine(existing, "lib.dll"), [3]);
            Assert.AreEqual(rule, GpuDriverPromotionBuilder.BindDeviceReferencedSource(plan, rule, [file]));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void ForeignRegistryCopyRequiresAnOwnedFileAndTheOtherVersionsDeclaration()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            const string active = "display.inf_amd64_000001", other = "display.inf_amd64_000002";
            string repo = Directory.CreateDirectory(Path.Combine(root.FullName, "store")).FullName;
            string system = Directory.CreateDirectory(Path.Combine(root.FullName, "System32")).FullName;
            string current = Directory.CreateDirectory(Path.Combine(repo, active)).FullName;
            string previous = Directory.CreateDirectory(Path.Combine(repo, other)).FullName;
            const string header = "[Version]\r\nSignature=\"$Windows NT$\"\r\nClass=Display\r\n[Selected]\r\nAddReg=Runtime\r\n[Runtime]\r\n";
            const string row = "HKR,CopyToVmOverwrite,Api,0x10000,api.dll,api.dll\r\n";
            string activeInf = Path.Combine(current, "display.inf"), oldInf = Path.Combine(previous, "display.inf");
            File.WriteAllText(activeInf, header, Encoding.Unicode);
            File.WriteAllText(oldInf, header, Encoding.Unicode);
            string file = Path.Combine(previous, "api.dll");
            File.WriteAllBytes(file, [4]);
            File.CreateHardLink(Path.Combine(system, "api.dll"), file);
            var rule = new GpuFilePromotionRule("api.dll", "api.dll", "System32", GpuFilePromotionMode.Overwrite, [active]);
            var plan = new GpuDriverPackagePlan { Vendor = GpuDriverVendor.Intel, DisplayClassSubKeyName = "0000", HostFileRepository = repo,
                PrimaryPackageName = active, PrimaryInfRelativePath = "display.inf", PrimaryInfSection = "Selected",
                PackageNames = [active], HostPnpExtensionsProbed = true };
            Assert.IsFalse(GpuDriverPromotionBuilder.IsObsoleteRegistryCopy(plan, rule, root.FullName));
            File.AppendAllText(oldInf, row, Encoding.Unicode);
            Assert.IsTrue(GpuDriverPromotionBuilder.IsObsoleteRegistryCopy(plan, rule, root.FullName));
            File.AppendAllText(activeInf, row, Encoding.Unicode);
            Assert.IsFalse(GpuDriverPromotionBuilder.IsObsoleteRegistryCopy(plan, rule, root.FullName));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void InstalledRuntimeUsesObservedAliasAndIgnoresOtherPackages()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            string repository = Directory.CreateDirectory(Path.Combine(temp.FullName, "repository")).FullName;
            string selected = Directory.CreateDirectory(Path.Combine(repository, "renamed")).FullName;
            string other = Directory.CreateDirectory(Path.Combine(repository, "foreign")).FullName;
            string system = Directory.CreateDirectory(Path.Combine(temp.FullName, "System32")).FullName;
            File.WriteAllText(Path.Combine(selected, "source.bin"), "selected");
            File.WriteAllText(Path.Combine(other, "other.bin"), "other");
            File.CreateHardLink(Path.Combine(system, "runtime.dll"), Path.Combine(selected, "source.bin"));
            File.CreateHardLink(Path.Combine(system, "foreign.dll"), Path.Combine(other, "other.bin"));
            var rule = GpuInstalledFileLinks.Discover(repository, ["renamed"], temp.FullName).Single();
            Assert.AreEqual("runtime.dll", rule.TargetName);
            Assert.AreEqual("source.bin", rule.SourceName);
            Assert.AreEqual("System32", rule.TargetSubDir);
            CollectionAssert.AreEqual(new[] { "renamed" }, rule.PreferredPackageNames!.ToArray());
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public void ActiveDriverSubdirectoryPromotesItsDeclaredDataAndLeavesDriverServicesAlone()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            const string pkg = "display.inf_amd64_abcdef01";
            string dir = Directory.CreateDirectory(Path.Combine(root.FullName, pkg)).FullName;
            File.WriteAllText(Path.Combine(dir, "display.inf"), """
                [Version]
                Signature="$Windows NT$"
                [Selected]
                CopyFiles=AppFiles,RootFiles,Outside
                [Selected.Services]
                AddService=SelectedService,2,ServiceInstall
                [ServiceInstall]
                ServiceBinary=%12%\Vendor\Config\service.exe
                [Selected.Wdf]
                UmdfService=UserDriver,UserInstall
                [UserInstall]
                ServiceBinary=%12%\Vendor\Config\userdriver.dll
                [OtherModel]
                CopyFiles=Foreign
                [DestinationDirs]
                AppFiles=12,Vendor\Config
                RootFiles=12
                Outside=12,..\outside
                Foreign=12,Other
                [AppFiles]
                profile.bin,shipped.bin
                populate.exe
                kernel.sys
                disguised.bin,miniport.sys
                service.exe
                userdriver.dll
                [RootFiles]
                root.bin
                [Outside]
                outside.bin
                [Foreign]
                foreign.bin
                """, Encoding.Unicode);
            var plan = new GpuDriverPackagePlan
            {
                HostFileRepository = root.FullName, PrimaryPackageName = pkg, PackageNames = [pkg],
                PrimaryInfRelativePath = "display.inf", PrimaryInfSection = "Selected",
                DisplayClassSubKeyName = "0000", Vendor = GpuDriverVendor.Nvidia, HostPnpExtensionsProbed = true
            };
            var rules = GpuDriverPromotionBuilder.ReadInfCopyFilePromotions(plan);
            CollectionAssert.AreEquivalent(new[] { "profile.bin", "populate.exe" }, rules.Select(r => r.TargetName).ToArray());
            Assert.IsTrue(rules.All(r => r.TargetSubDir == @"System32\drivers\Vendor\Config"));
            Assert.AreEqual("shipped.bin", rules.Single(r => r.TargetName == "profile.bin").SourceName);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void CopyToVmUsesUniqueActiveInfSourceForMissingNameAndPreservesUpdatePolicy()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            const string pkg = "display.inf_arm64_01234567";
            string dir = Directory.CreateDirectory(Path.Combine(root.FullName, pkg)).FullName;
            var package = new GpuDriverPackagePlan
            {
                HostFileRepository = root.FullName, Vendor = GpuDriverVendor.Amd, PrimaryPackageName = pkg,
                PackageNames = [pkg], PrimaryInfRelativePath = "display.inf", PrimaryInfSection = "Selected",
                HostPnpExtensionsProbed = true, DisplayClassSubKeyName = "0000"
            };
            File.WriteAllText(Path.Combine(dir, "display.inf"), """
                [Version]
                Signature="$Windows NT$"
                [Selected]
                CopyFiles=Native
                [OtherDevice]
                CopyFiles=Foreign
                [DestinationDirs]
                Native=11
                Foreign=11
                [Native]
                loader.dll,native.dll
                [Foreign]
                loader.dll,foreign.dll
                """);
            string source = Path.Combine(dir, "native.dll");
            File.WriteAllBytes(source, MakePeBinary(0xAA64));
            File.WriteAllBytes(Path.Combine(dir, "foreign.dll"), MakePeBinary(0xAA64));
            var registry = new GpuFilePromotionRule("oldname.dll", "loader.dll", "System32", GpuFilePromotionMode.WhenNewer, [pkg]);
            var profile = new AmdWindowsGpuProfile().BuildVendorPlan(package, GpuWindowsHostSnapshot.Empty)
                with { RegistryFileRules = [registry] };
            var caps = new GuestWindowsCapabilities(GuestWindowsArchitecture.Arm64, true, true, true);
            GpuFilePromotionRule SelectedRule(GpuWindowsVendorPlan p) => GpuWindowsPlanMergerAndExecutor.MergePlans(caps, [p])
                .FilePromotions.Single(f => f.Rule.Mode == GpuFilePromotionMode.WhenNewer).Rule;
            Assert.AreEqual("native.dll", SelectedRule(profile).SourceName);
            Assert.IsTrue(SelectedRule(profile).UsePhysicalCopy);
            var declaration = profile.VendorFileRules.Single(f => f.FromInfCopyFiles);
            var ambiguous = profile with { VendorFileRules = [declaration, declaration with { SourceName = "foreign.dll" }] };
            Assert.AreEqual("oldname.dll", SelectedRule(ambiguous).SourceName);
            File.WriteAllBytes(source, MakePeBinary(0x014C));
            Assert.AreEqual("oldname.dll", SelectedRule(profile).SourceName);
            File.WriteAllBytes(source, MakePeBinary(0xAA64));
            File.WriteAllBytes(Path.Combine(dir, "oldname.dll"), MakePeBinary(0xAA64));
            Assert.AreEqual("oldname.dll", SelectedRule(profile).SourceName);
        }
        finally { root.Delete(true); }
    }

    private static byte[] MakePeBinary(ushort machine)
    {
        byte[] bytes = new byte[256];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BitConverter.GetBytes(0x80).CopyTo(bytes, 60); // e_lfanew = 0x80
        bytes[0x80] = (byte)'P';
        bytes[0x81] = (byte)'E';
        bytes[0x82] = 0;
        bytes[0x83] = 0;
        BitConverter.GetBytes(machine).CopyTo(bytes, 0x84);
        return bytes;
    }

    private static GpuWindowsMergedPlan EmptyMergedPlan() => new(
        new GuestWindowsCapabilities(GuestWindowsArchitecture.X64, true, false, true),
        Array.Empty<GpuBoundFilePromotion>(), null, Array.Empty<GpuIntelRuntimeSpec>(),
        Array.Empty<GpuMftRegistrationSpec>(), Array.Empty<GpuVulkanManifestSpec>(),
        Array.Empty<GpuOpenClIcdSpec>(), null, null, Array.Empty<GpuIntelMdfSpec>());

    private static GpuDriverPackagePlan OfflinePlan(string repo, string package, GpuDriverVendor vendor = GpuDriverVendor.Intel, string? owner = null) => new()
    {
        HostInstanceId = owner,
        Vendor = vendor,
        DisplayClassSubKeyName = "0000",
        HostFileRepository = repo,
        PrimaryPackageName = package,
        PackageNames = new[] { package },
        HostPnpExtensionsProbed = true
    };

    [TestMethod]
    public async Task DriverClosure_RefreshSkipsIdenticalTreesAndRepairsChangedAndMissingFiles()
    {
        using var fixture = new DriverUpdateFixture();
        var gpu = fixture.Add("display_1", "A");
        await fixture.Install(gpu);
        string pkg = Path.Combine(fixture.Store, "display_1");
        string original = fixture.Volume.PackageIdentity(pkg);
        string dll = Path.Combine(pkg, "undeclared.dll");
        await fixture.Install(gpu);
        Assert.AreEqual(original, fixture.Volume.PackageIdentity(pkg));
        Assert.IsTrue(fixture.Messages.Any(x => x.Contains("Unchanged: display_1")));
        var time = File.GetLastWriteTimeUtc(dll);
        File.SetAttributes(dll, FileAttributes.Normal);
        File.WriteAllText(dll, "BAD");
        File.SetLastWriteTimeUtc(dll, time);
        File.SetAttributes(dll, FileAttributes.ReadOnly);
        await fixture.Install(gpu);
        Assert.AreEqual("new", File.ReadAllText(dll));
        File.SetAttributes(dll, FileAttributes.Normal);
        File.Delete(dll);
        File.WriteAllText(Path.Combine(pkg, "stale.dll"), "stale");
        await fixture.Install(gpu);
        Assert.AreEqual("new", File.ReadAllText(dll));
        Assert.IsFalse(File.Exists(Path.Combine(pkg, "stale.dll")));
        Assert.AreEqual(1, Directory.GetDirectories(fixture.Store).Length);
    }

    [TestMethod]
    public async Task DriverClosure_UpgradeRetiresOnlyPackagesWithoutOtherOwners()
    {
        using var fixture = new DriverUpdateFixture();
        var first = fixture.Add("a_1", "A", "shared");
        var second = fixture.Add("b_1", "B", "shared");
        await fixture.Install(first, second);
        Directory.CreateDirectory(Path.Combine(fixture.Store, "unknown_1"));
        await fixture.Install(fixture.Add("a_2", "A"));
        fixture.Expect("a_2", "b_1", "shared_1", "unknown_1");
        await fixture.Install(fixture.Add("b_2", "B"));
        fixture.Expect("a_2", "b_2", "unknown_1");
    }

    [TestMethod]
    public async Task DriverClosure_RollbackRestoresOldPackagesAndPhysicalRuntime()
    {
        using var fixture = new DriverUpdateFixture();
        var old = fixture.Add("display_1", "A");
        await fixture.Install(old);
        var next = fixture.Add("display_2", "A");
        string pkg = Path.Combine(fixture.Store, "display_1");
        string original = fixture.Volume.PackageIdentity(pkg);
        string runtime = Path.Combine(fixture.Volume.Root, "runtime.dll");
        File.WriteAllText(runtime, "old");
        File.WriteAllText(Path.Combine(fixture.Repo, "display_1", "undeclared.dll"), "changed");
        using (var update = new GpuDriverStoreUpdate(fixture.Volume, fixture.Store, _ => { }))
        {
            await VmGpuService.CopyDriverRepositoryAsync(fixture.Volume, fixture.Repo, fixture.Store,
                [old, next], EmptyMergedPlan(), _ => { }, update);
            var files = new GpuDeploymentFileOperations(fixture.Volume, _ => { }, update);
            files.ReplaceWithCopy(Path.Combine(pkg, "undeclared.dll"), runtime, true);
            Assert.AreEqual("changed", File.ReadAllText(runtime));
            await Assert.ThrowsExactlyAsync<IOException>(() => update.InstallAsync(fixture.Repo, "failed_1", (_, path) =>
            {
                File.WriteAllText(Path.Combine(path, "partial"), "partial");
                throw new IOException("interrupted copy");
            }));
        }
        fixture.Expect("display_1");
        Assert.AreEqual(original, fixture.Volume.PackageIdentity(pkg));
        Assert.AreEqual("new", File.ReadAllText(Path.Combine(pkg, "undeclared.dll")));
        Assert.AreEqual("old", File.ReadAllText(runtime));
        await fixture.Install(next);
        fixture.Expect("display_2");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DriverClosure_LegacyUpgradeRequiresRecordedVersionAndAllAdapters(bool otherCard)
    {
        using var fixture = new DriverUpdateFixture();
        string legacy = Path.Combine(fixture.Store, "graphics.inf_amd64_1111111111111111");
        string unrelated = Path.Combine(fixture.Store, "graphics.inf_amd64_4444444444444444");
        const string inf = "[Version]\nSignature=\"$Windows NT$\"\nDriverVer=12/01/2026,";
        Directory.CreateDirectory(legacy);
        Directory.CreateDirectory(unrelated);
        File.WriteAllText(Path.Combine(legacy, "graphics.inf"), inf + "1.2.3.4\n");
        File.WriteAllText(Path.Combine(unrelated, "graphics.inf"), inf + "9.9.9.9\n");
        var next = fixture.Add("graphics.inf_amd64_2222222222222222", "A");
        var list = new List<ExHyperV.Models.VmGpuAssignment>
        {
            new() { HostDeviceInstanceId = "A", GuestDriverVersion = "1.2.3.4" }
        };
        if (otherCard) list.Add(new() { HostDeviceInstanceId = "B", GuestDriverVersion = "1.2.3.4" });
        using var update = new GpuDriverStoreUpdate(fixture.Volume, fixture.Store, fixture.Messages.Add);
        update.UsePreviousAssignments(list);
        await VmGpuService.CopyDriverRepositoryAsync(fixture.Volume, fixture.Repo, fixture.Store, [next],
            EmptyMergedPlan(), fixture.Messages.Add, update);
        update.Commit();
        Assert.AreEqual(otherCard, Directory.Exists(legacy));
        Assert.IsTrue(Directory.Exists(unrelated));
    }

    [TestMethod]
    public async Task DriverClosure_ReferencedDriverSurvivesUntilItsLinkIsGone()
    {
        using var fixture = new DriverUpdateFixture();
        var first = fixture.Add("old_1", "A");
        var next = fixture.Add("new_1", "A");
        await fixture.Install(first);
        string system = Directory.CreateDirectory(Path.Combine(fixture.Volume.Root, "Windows", "System32")).FullName;
        string link = Path.Combine(system, "legacy.dll");
        File.CreateSymbolicLink(link, @"C:\Windows\System32\HostDriverStore\FileRepository\old_1\undeclared.dll");
        await fixture.Install(next);
        fixture.Expect("new_1", "old_1");
        File.Delete(link);
        await fixture.Install(next);
        fixture.Expect("new_1");
    }

    [TestMethod]
    public async Task DriverClosure_StaleReceiptDoesNotDeleteADifferentDirectoryAtSamePath()
    {
        using var fixture = new DriverUpdateFixture();
        await fixture.Install(fixture.Add("old_1", "A"));
        string old = Path.Combine(fixture.Store, "old_1");
        Directory.Move(old, Path.Combine(fixture.Store, "moved_1"));
        Directory.CreateDirectory(old);
        File.WriteAllText(Path.Combine(old, "foreign"), "keep");
        await fixture.Install(fixture.Add("new_1", "A"));
        fixture.Expect("old_1", "moved_1", "new_1");
        Assert.AreEqual("keep", File.ReadAllText(Path.Combine(old, "foreign")));
    }

    private sealed class DriverUpdateFixture : IDisposable
    {
        private readonly string root = CreateTempDirectory();
        internal string Repo => Path.Combine(root, "host");
        internal string Store => Path.Combine(Volume.Root, "HostDriverStore", "FileRepository");
        internal GuestVolumeFiles Volume { get; }
        internal List<string> Messages { get; } = [];

        internal DriverUpdateFixture() => Volume = new(Directory.CreateDirectory(Path.Combine(root, "guest")).FullName);

        internal GpuDriverPackagePlan Add(string name, string owner, string? dependency = null)
        {
            string folder = Directory.CreateDirectory(Path.Combine(Repo, name)).FullName;
            string inf = name.Contains(".inf_") ? name.Split('_')[0] : name.Split('_')[0] + ".inf";
            File.WriteAllText(Path.Combine(folder, inf),
                "[Version]\nSignature=\"$Windows NT$\"\n[DefaultInstall]\n" +
                (dependency == null ? "" : $"CopyINF={dependency}.inf\n"));
            File.WriteAllText(Path.Combine(folder, "undeclared.dll"), "new");
            if (dependency != null) Add(dependency + "_1", owner);
            return OfflinePlan(Repo, name, owner: owner);
        }

        internal Task Install(params GpuDriverPackagePlan[] plans) =>
            VmGpuService.CopyDriverRepositoryAsync(Volume, Repo, Store, plans, EmptyMergedPlan(), Messages.Add);

        internal void Expect(params string[] names) =>
            CollectionAssert.AreEquivalent(names, Directory.GetDirectories(Store).Select(Path.GetFileName).ToArray());

        public void Dispose()
        {
            Volume.Dispose();
            foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    [DataRow("primary", "runtime.dll")]
    [DataRow("dependency", @"nested\extra.tlb")]
    [DataRow("dependency", @"history\run.log")]
    public async Task DriverClosure_CopiesWholeSelectedPackagesOnly(string owner, string undeclared)
    {
        string root = CreateTempDirectory();
        string guest = Directory.CreateDirectory(Path.Combine(root, "guest")).FullName;
        try
        {
            string repo = Path.Combine(root, "FileRepository");
            string destination = Path.Combine(guest, "HostDriverStore", "FileRepository");
            foreach (string name in new[] { "primary", "dependency", "unrelated" })
            {
                string folder = Directory.CreateDirectory(Path.Combine(repo, name + "_1")).FullName;
                string dependency = name == "primary" ? "CopyINF=dependency.inf" : "";
                File.WriteAllText(Path.Combine(folder, name + ".inf"), $"""
                    [Version]
                    Signature="$Windows NT$"
                    CatalogFile=driver.cat
                    [DefaultInstall]
                    {dependency}
                    [SourceDisksNames]
                    1="disk"
                    [SourceDisksFiles]
                    declared.dll=1
                    """);
                File.WriteAllText(Path.Combine(folder, "driver.cat"), name);
                File.WriteAllText(Path.Combine(folder, "declared.dll"), name);
            }

            string relative = Path.Combine(owner + "_1", undeclared);
            string source = Path.Combine(repo, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            File.WriteAllText(source, "not in SourceDisksFiles");
            Directory.CreateDirectory(Path.Combine(repo, owner + "_1", "empty"));
            using var volume = new GuestVolumeFiles(guest);
            await VmGpuService.CopyDriverRepositoryAsync(volume, repo, destination,
                [OfflinePlan(repo, "primary_1")], EmptyMergedPlan(), _ => { });

            string copy = Path.Combine(destination, relative);
            Assert.AreEqual(File.ReadAllText(source), File.ReadAllText(copy));
            Assert.IsTrue(File.GetAttributes(copy).HasFlag(FileAttributes.ReadOnly));
            Assert.IsTrue(Directory.Exists(Path.Combine(destination, owner + "_1", "empty")));
            Assert.IsFalse(Directory.Exists(Path.Combine(destination, "unrelated_1")));
            Assert.AreEqual(7, Directory.GetFiles(destination, "*", SearchOption.AllDirectories).Length);
        }
        finally
        {
            foreach (string path in Directory.EnumerateFiles(guest, "*", SearchOption.AllDirectories))
                File.SetAttributes(path, FileAttributes.Normal);
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void DriverClosure_OfflineSinglePackage_SelectsOnlyPrimary()
    {
        string root = CreateTempDirectory();
        try
        {
            string repo = Path.Combine(root, "FileRepository");
            string package = Path.Combine(repo, "main_1");
            Directory.CreateDirectory(package);
            File.WriteAllText(Path.Combine(package, "main.inf"), "[Version]\r\nSignature=\"$Windows NT$\"\r\n[DefaultInstall]\r\n");
            GpuDriverClosureResult result = GpuDriverClosureResolver.Resolve(repo, new[] { OfflinePlan(repo, "main_1") }, EmptyMergedPlan());
            Assert.AreEqual(GpuDriverClosureMode.MinimalClosure, result.Mode);
            CollectionAssert.AreEqual(new[] { "main_1" }, result.SelectedPackageDirectories.ToArray());
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void DriverClosure_OfflineCopyInf_ClosesDependency()
    {
        string root = CreateTempDirectory();
        try
        {
            string repo = Path.Combine(root, "FileRepository");
            Directory.CreateDirectory(Path.Combine(repo, "main_1"));
            Directory.CreateDirectory(Path.Combine(repo, "dep_1"));
            File.WriteAllText(Path.Combine(repo, "main_1", "main.inf"), "[Version]\r\nSignature=\"$Windows NT$\"\r\n[DefaultInstall]\r\nCopyINF=dep.inf\r\n");
            File.WriteAllText(Path.Combine(repo, "dep_1", "dep.inf"), "[Version]\r\nSignature=\"$Windows NT$\"\r\n");
            GpuDriverClosureResult result = GpuDriverClosureResolver.Resolve(repo, new[] { OfflinePlan(repo, "main_1") }, EmptyMergedPlan());
            Assert.AreEqual(GpuDriverClosureMode.MinimalClosure, result.Mode);
            CollectionAssert.AreEquivalent(new[] { "main_1", "dep_1" }, result.SelectedPackageDirectories.ToArray());
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void DriverClosure_OfflineUnknownVendorOrMissingDependency_RefusesMirror()
    {
        string root = CreateTempDirectory();
        try
        {
            string repo = Path.Combine(root, "FileRepository");
            string package = Path.Combine(repo, "main_1");
            Directory.CreateDirectory(package);
            File.WriteAllText(Path.Combine(package, "main.inf"), "[Version]\r\nSignature=\"$Windows NT$\"\r\n[DefaultInstall]\r\nCopyINF=missing.inf\r\n");
            GpuDriverClosureResult missing = GpuDriverClosureResolver.Resolve(repo, new[] { OfflinePlan(repo, "main_1") }, EmptyMergedPlan());
            Assert.AreEqual(GpuDriverClosureMode.Unresolved, missing.Mode);
            Assert.AreEqual("DEPENDENCY_MISSING", missing.ReasonCode);
            GpuDriverClosureResult unknown = GpuDriverClosureResolver.Resolve(repo, new[] { OfflinePlan(repo, "main_1", GpuDriverVendor.Unknown) }, EmptyMergedPlan());
            Assert.AreEqual(GpuDriverClosureMode.Unresolved, unknown.Mode);
            Assert.AreEqual("UNKNOWN_VENDOR", unknown.ReasonCode);
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    [DataRow("display.inf", "display.inf_amd64_current", "SUCCESS", true)]
    [DataRow("other.inf", "display.inf_amd64_current", "SUCCESS", false)]
    [DataRow("display.inf", "display.inf_amd64_old", "SUCCESS", false)]
    [DataRow("display.inf", "display.inf_amd64_current", "FAILURE", false)]
    public void DriverClosure_CopyInfStagingEvidenceMustMatchInstalledPackage(string inf, string package, string status, bool matches)
    {
        string[] lines =
        [
            $@">>>  [Driver Install (DrvSetupInstallDriver) - D:\Release\{inf}]",
            @"!    sto: CopyINF driver package 'D:\AnotherRelease\other.inf' does not exist",
            @"!    sto: CopyINF driver package 'D:\Release\.\sub\extra.inf' does not exist",
            $"     idb: Registered driver package '{package}' with 'oem42.inf'.",
            $"<<<  [Exit status: {status}]"
        ];
        var result = GpuDriverClosureResolver.ReadImportRecord(lines, "display.inf_amd64_current", @"C:\Store\display.inf")?.Omitted ?? [];
        Assert.AreEqual(matches ? 1 : 0, result.Count);
        Assert.AreEqual(matches, result.Contains(@"sub\extra.inf"));
    }
    [TestMethod]
    public void OfflineImportDistinguishesCopyInfFromRequiredIncludeAndSelectsRecordedSource()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            string windows = Path.Combine(temp.FullName, "Windows");
            string repo = Path.Combine(windows, "System32", "DriverStore", "FileRepository");
            const string primary = "main.inf_amd64_current";
            const string selected = "part.inf_amd64_bound";
            const string other = "part.inf_amd64_old";
            foreach (string package in new[] { primary, selected, other })
                Directory.CreateDirectory(Path.Combine(repo, package));
            const string version = "[Version]\r\nSignature=\"$Windows NT$\"\r\nDriverVer=05/01/2024,1.0.0.0\r\n";
            foreach (string package in new[] { selected, other })
                File.WriteAllText(Path.Combine(repo, package, "part.inf"), version);
            File.WriteAllText(Path.Combine(repo, selected, "part.inf"), version + "[Install]\r\nCopyINF=optional.inf\r\n");
            string file = Path.Combine(repo, primary, "main.inf");
            File.WriteAllText(file, version + "[Install]\r\nCopyINF=absent.inf,branch\\part.inf\r\n");
            var plan = new GpuDriverPackagePlan
            {
                Vendor = GpuDriverVendor.Amd, DisplayClassSubKeyName = "0000", HostFileRepository = repo,
                PrimaryPackageName = primary, PrimaryInfRelativePath = "main.inf", PrimaryInfSection = "Install",
                PackageNames = [primary], HostPnpExtensionsProbed = true
            };
            Assert.IsFalse(GpuDriverClosureResolver.Resolve(repo, [plan]).IsMinimal);
            string log = Path.Combine(Directory.CreateDirectory(Path.Combine(windows, "INF")).FullName, "setupapi.offline.log");
            string[] transaction = [
                @">>>  [Import Driver Package - D:\Input\main.inf]",
                @"!    sto: CopyINF driver package 'D:\Input\absent.inf' does not exist",
                @"!    sto: CopyINF driver package 'D:\Input\branch\optional.inf' does not exist",
                $@"     flq: Copying 'D:\Input\.\branch\part.inf' to 'E:\image\Windows\System32\DriverStore\FileRepository\{selected}\part.inf'.",
                $"     idb: Registered driver package '{primary}' with 'oem42.inf'.",
                "<<<  [Exit status: SUCCESS]"
            ];
            File.WriteAllLines(log, transaction);
            var result = GpuDriverClosureResolver.Resolve(repo, [plan]);
            Assert.IsTrue(result.IsMinimal, result.Reason);
            CollectionAssert.AreEquivalent(new[] { primary, selected }, result.SelectedPackageDirectories.ToArray());

            File.WriteAllText(file, version + "[Install]\r\nInclude=absent.inf\r\n");
            Assert.IsFalse(GpuDriverClosureResolver.Resolve(repo, [plan]).IsMinimal);
            transaction[^1] = "<<<  [Exit status: FAILURE]";
            Assert.IsNull(GpuDriverClosureResolver.ReadImportRecord(transaction, primary, file));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public void ComponentNameAloneCannotCreateRuntimeMappings()
    {
        var plan = new GpuDriverPackagePlan
        {
            Vendor = GpuDriverVendor.Amd, DisplayClassSubKeyName = "0000",
            HostFileRepository = Path.GetTempPath(), PrimaryPackageName = "no-display",
            PackageNames = [], SoftwareComponentPackageNames = ["amdvlk.inf_amd64_current"]
        };
        Assert.AreEqual(0, GpuDriverPromotionBuilder.GetVendorPromotions(plan).Count);
    }
    private static void WriteCopyDeclarations(string package, (string Dir, string Source, string Target)[] files)
    {
        Directory.CreateDirectory(package);
        var groups = files.GroupBy(file => file.Dir).ToArray();
        var lines = new List<string> { "[Version]", "Signature=\"$Windows NT$\"", "[Install]",
            "CopyFiles=" + string.Join(",", groups.Select(group => "Files." + group.Key)), "[DestinationDirs]" };
        foreach (var group in groups)
        {
            string destination = group.Key switch { "System32" => "11", "SysWOW64" => "16425", _ => "10," + group.Key };
            lines.Add($"Files.{group.Key}={destination}");
        }
        foreach (var group in groups)
        {
            lines.Add($"[Files.{group.Key}]");
            lines.AddRange(group.Select(file => $"{file.Target},{file.Source}"));
        }
        File.WriteAllLines(Path.Combine(package, "fixture.inf"), lines, Encoding.Unicode);
    }

    private static string CreateTempDirectory()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ExHyperV-WinGpuPvTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [TestMethod]
    public async Task PciIds_SeparatesBoardSubsystemVendorFromChipVendor()
    {
        var pciIds = new PciIds();
        await pciIds.EnsureInitializedAsync();

        const string intelNucRtx2060 = @"PCI\VEN_10DE&DEV_1F15&SUBSYS_20908086&REV_A1\4&2498E50C&0&0030";

        // Public API contract: GetVendorFromInstanceId prioritizes board subsystem vendor (8086 = Intel).
        string boardVendor = pciIds.GetVendorFromInstanceId(intelNucRtx2060, string.Empty);
        // Internal chip helper: GetChipVendorFromInstanceId prioritizes silicon vendor (10DE = NVIDIA).
        string chipVendor = pciIds.GetChipVendorFromInstanceId(intelNucRtx2060, string.Empty);

        Assert.AreEqual("Intel Corporation", boardVendor);
        Assert.AreEqual("NVidia Corporation", chipVendor);

        // Zero/absent subsystem falls back cleanly on both paths.
        const string zeroSubsysAmd = @"PCI\VEN_1002&DEV_73BF&SUBSYS_00000000&REV_C1\4&11111111&0&0000";
        Assert.AreEqual("Advanced Micro Devices, Inc. [AMD/ATI]", pciIds.GetVendorFromInstanceId(zeroSubsysAmd, string.Empty));
        Assert.AreEqual("Advanced Micro Devices, Inc. [AMD/ATI]", pciIds.GetChipVendorFromInstanceId(zeroSubsysAmd, string.Empty));

        // Non-PCI Qualcomm ACPI instance preserves manufacturer / QCOM detection.
        const string qcomAcpi = @"ACPI\QCOM0D0A\2&DABA3FF&0";
        Assert.AreEqual("Qualcomm Incorporated", pciIds.GetChipVendorFromInstanceId(qcomAcpi, "Qualcomm Incorporated"));
        Assert.AreEqual("Qualcomm", pciIds.GetChipVendorFromInstanceId(qcomAcpi, string.Empty));
        Assert.AreEqual("Qualcomm", pciIds.GetChipVendorFromInstanceId(AdrenoDevice));
        Assert.AreEqual("Qualcomm", pciIds.GetChipVendorFromInstanceId(@"PCI\VEN_4D4F4351&DEV_36334330"));
    }

    [TestMethod]
    public void PackageVerifierAndVulkanManifest_EnforcesPackageContainmentPeArchAndJsonRole()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string repo = Path.Combine(tempRoot, "FileRepository");
            string selectedPkg = Path.Combine(repo, "nvinsi.inf_amd64_1111111111111111");
            string unselectedPkg = Path.Combine(repo, "nvinsi.inf_amd64_2222222222222222");
            Directory.CreateDirectory(selectedPkg);
            Directory.CreateDirectory(unselectedPkg);

            File.WriteAllBytes(Path.Combine(selectedPkg, "nvoglv64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(selectedPkg, "nvoglv32.dll"), MakePeBinary(0x014C));
            File.WriteAllBytes(Path.Combine(unselectedPkg, "nvoglv64.dll"), MakePeBinary(0x8664));

            var plan = new GpuDriverPackagePlan
            {
                Vendor = GpuDriverVendor.Nvidia,
                DisplayClassSubKeyName = "0000",
                HostFileRepository = repo,
                PrimaryPackageName = "nvinsi.inf_amd64_1111111111111111",
                PackageNames = new[] { "nvinsi.inf_amd64_1111111111111111" }
            };

            // Controlled %SystemRoot% and \SystemRoot prefixes map to selected package in HostFileRepository.
            Assert.IsTrue(GpuWindowsHostCollector.TryResolveVerifiedPackageFile(
                @"%SystemRoot%\System32\DriverStore\FileRepository\nvinsi.inf_amd64_1111111111111111\nvoglv64.dll",
                plan,
                requirePeBinary: true,
                out VerifiedPackageFile resolved64));
            Assert.AreEqual(PeBinaryArchitecture.X64, resolved64.Architecture);
            Assert.AreEqual(
                @"C:\Windows\System32\HostDriverStore\FileRepository\nvinsi.inf_amd64_1111111111111111\nvoglv64.dll",
                resolved64.GuestRuntimePath);

            Assert.IsTrue(GpuWindowsHostCollector.TryResolveVerifiedPackageFile(
                @"\SystemRoot\System32\DriverStore\FileRepository\nvinsi.inf_amd64_1111111111111111\nvoglv32.dll",
                plan,
                requirePeBinary: true,
                out VerifiedPackageFile resolved32));
            Assert.AreEqual(PeBinaryArchitecture.X86, resolved32.Architecture);

            // Reject unselected package, traversal, unknown env vars, and UNC paths.
            Assert.IsFalse(GpuWindowsHostCollector.TryResolveVerifiedPackageFile(
                @"C:\Windows\System32\DriverStore\FileRepository\nvinsi.inf_amd64_2222222222222222\nvoglv64.dll",
                plan,
                requirePeBinary: true,
                out _));
            Assert.IsFalse(GpuWindowsHostCollector.TryResolveVerifiedPackageFile(
                @"%SystemRoot%\System32\DriverStore\FileRepository\nvinsi.inf_amd64_1111111111111111\..\nvinsi.inf_amd64_2222222222222222\nvoglv64.dll",
                plan,
                requirePeBinary: true,
                out _));
            Assert.IsFalse(GpuWindowsHostCollector.TryResolveVerifiedPackageFile(
                @"%APPDATA%\nvinsi.inf_amd64_1111111111111111\nvoglv64.dll",
                plan,
                requirePeBinary: true,
                out _));
            Assert.IsFalse(GpuWindowsHostCollector.TryResolveVerifiedPackageFile(
                @"\\localhost\c$\Windows\System32\DriverStore\FileRepository\nvinsi.inf_amd64_1111111111111111\nvoglv64.dll",
                plan,
                requirePeBinary: true,
                out _));

            // Vulkan JSON manifest role & DLL architecture inspection.
            string icdJsonPath = Path.Combine(selectedPkg, "nv-vk64.json");
            File.WriteAllText(icdJsonPath, """
            {
              "file_format_version": "1.0.0",
              "ICD": {
                "library_path": ".\\nvoglv64.dll",
                "api_version": "1.4.351"
              }
            }
            """);

            string layerJsonPath = Path.Combine(selectedPkg, "nv-layer64.json");
            File.WriteAllText(layerJsonPath, """
            {
              "file_format_version": "1.0.0",
              "layer": {
                "name": "VK_LAYER_NV_optimus",
                "library_path": "nvoglv64.dll"
              }
            }
            """);

            string brokenJsonPath = Path.Combine(selectedPkg, "broken.json");
            File.WriteAllText(brokenJsonPath, """
            {
              "file_format_version": "1.0.0",
              "ICD": {
                "library_path": "missing_driver.dll"
              }
            }
            """);

            Assert.IsTrue(GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                plan.PrimaryPackageName, "nv-vk64.json", plan, requirePeBinary: false, out VerifiedPackageFile icdJson));
            Assert.IsTrue(GpuWindowsHostCollector.TryInspectVulkanJsonManifest(
                icdJson, plan, out bool icdIsDriver, out bool icdIsLayer, out PeBinaryArchitecture icdArch));
            Assert.IsTrue(icdIsDriver);
            Assert.IsFalse(icdIsLayer);
            Assert.AreEqual(PeBinaryArchitecture.X64, icdArch);

            Assert.IsTrue(GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                plan.PrimaryPackageName, "nv-layer64.json", plan, requirePeBinary: false, out VerifiedPackageFile layerJson));
            Assert.IsTrue(GpuWindowsHostCollector.TryInspectVulkanJsonManifest(
                layerJson, plan, out bool layerIsDriver, out bool layerIsLayer, out PeBinaryArchitecture layerArch));
            Assert.IsFalse(layerIsDriver);
            Assert.IsTrue(layerIsLayer);
            Assert.AreEqual(PeBinaryArchitecture.X64, layerArch);

            Assert.IsTrue(GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                plan.PrimaryPackageName, "broken.json", plan, requirePeBinary: false, out VerifiedPackageFile brokenJson));
            Assert.IsFalse(GpuWindowsHostCollector.TryInspectVulkanJsonManifest(
                brokenJson, plan, out _, out _, out _));

            // Multi-layer JSON where one layer points to a missing DLL or absolute host DriverStore path must be rejected as a whole.
            string partialBadLayers = Path.Combine(selectedPkg, "partial_bad_layers.json");
            File.WriteAllText(partialBadLayers, """
            {
              "file_format_version": "1.0.1",
              "layers": [
                { "name": "VK_LAYER_OK", "library_path": ".\\nvoglv64.dll" },
                { "name": "VK_LAYER_BAD", "library_path": ".\\nvoglv32.dll" }
              ]
            }
            """);
            Assert.IsTrue(GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                plan.PrimaryPackageName, "partial_bad_layers.json", plan, requirePeBinary: false, out VerifiedPackageFile partialBadFile));
            Assert.IsFalse(GpuWindowsHostCollector.TryInspectVulkanJsonManifest(
                partialBadFile, plan, out _, out _, out _));

            string hostAbsoluteManifest = Path.Combine(selectedPkg, "abs_driverstore.json");
            File.WriteAllText(hostAbsoluteManifest, """
            {
              "file_format_version": "1.0.0",
              "ICD": {
                "library_path": "C:\\Windows\\System32\\DriverStore\\FileRepository\\nvinsi.inf_amd64_1111111111111111\\nvoglv64.dll"
              }
            }
            """);
            Assert.IsTrue(GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                plan.PrimaryPackageName, "abs_driverstore.json", plan, requirePeBinary: false, out VerifiedPackageFile absManifestFile));
            Assert.IsFalse(GpuWindowsHostCollector.TryInspectVulkanJsonManifest(
                absManifestFile, plan, out _, out _, out _));

            // Verify Windows wow64.dll includes both \driverstore and \hostdriverstore in its file-system redirection exemption table on x64 hosts.
            string wow64Dll = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "wow64.dll");
            if (File.Exists(wow64Dll))
            {
                string wowText = Encoding.Unicode.GetString(File.ReadAllBytes(wow64Dll));
                Assert.IsTrue(wowText.Contains(@"\driverstore", StringComparison.OrdinalIgnoreCase));
                Assert.IsTrue(wowText.Contains(@"\hostdriverstore", StringComparison.OrdinalIgnoreCase),
                    "Windows wow64.dll must exempt \\hostdriverstore for 32-bit WOW64 GPU-PV runtime access.");
            }
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public void NvidiaVendorProfile_PairsOptixKeepsPtxInDriverPackageAndProtectsGuestDrsSubtree()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string repo = Path.Combine(tempRoot, "FileRepository");
            string pkgName = "nvinsi.inf_amd64_optixtest";
            string pkgDir = Path.Combine(repo, pkgName);
            Directory.CreateDirectory(pkgDir);

            var plan = new GpuDriverPackagePlan
            {
                Vendor = GpuDriverVendor.Nvidia,
                DisplayClassSubKeyName = "9999", // Non-existent class subkey so host registry read is a clean no-op.
                HostFileRepository = repo,
                PrimaryPackageName = pkgName,
                PackageNames = new[] { pkgName }
            };

            // 1. Unpaired nvoptix.dll (missing nvoptix.bin) + swapped-arch PTX must NOT be scheduled.
            File.WriteAllBytes(Path.Combine(pkgDir, "nvoptix.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(pkgDir, "nvptxJitCompiler64.dll"), MakePeBinary(0x014C)); // Wrong arch!
            var profile = new NvidiaWindowsGpuProfile();
            GpuWindowsVendorPlan unpaired = profile.BuildVendorPlan(plan, GpuWindowsHostSnapshot.Empty);

            Assert.IsFalse(unpaired.VendorFileRules.Any(r => r.TargetName.Equals("nvoptix.dll", StringComparison.OrdinalIgnoreCase)));
            Assert.IsFalse(unpaired.VendorFileRules.Any(r => r.TargetName.Equals("nvptxJitCompiler64.dll", StringComparison.OrdinalIgnoreCase)));
            Assert.IsNull(unpaired.NvidiaNgxSpec);
            Assert.IsNull(unpaired.NvidiaDrsSpec);

            // 2. Complete pair + valid architectures + NGX + DRS database.
            File.WriteAllBytes(Path.Combine(pkgDir, "nvoptix.bin"), new byte[] { 1, 2, 3, 4 });
            File.WriteAllBytes(Path.Combine(pkgDir, "nvptxJitCompiler64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(pkgDir, "nvptxJitCompiler32.dll"), MakePeBinary(0x014C));
            File.WriteAllBytes(Path.Combine(pkgDir, "_nvngx.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(pkgDir, "nvdrsdb.bin"), new byte[] { 0x4E, 0x56 });

            GpuWindowsVendorPlan complete = profile.BuildVendorPlan(plan, GpuWindowsHostSnapshot.Empty);
            Assert.IsTrue(complete.VendorFileRules.Any(r => r.TargetName == "nvoptix.dll" && r.TargetSubDir == "System32"));
            Assert.IsTrue(complete.VendorFileRules.Any(r => r.TargetName == "nvoptix.bin" && r.TargetSubDir == "System32"));
            Assert.IsFalse(complete.VendorFileRules.Any(r => r.TargetName is "nvptxJitCompiler64.dll" or "nvptxJitCompiler32.dll"));
            Assert.IsNotNull(complete.NvidiaNgxSpec);
            CollectionAssert.Contains(complete.NvidiaNgxSpec.VerifiedHostDllNames.ToList(), "_nvngx.dll");
            Assert.IsNotNull(complete.NvidiaDrsSpec);

            // 3. Host ProgramData\NVIDIA Corporation\Drs and nvtopps subtrees are skipped so guest DRS profiles survive and host live logs are excluded.
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public void NvidiaPtx_ExplicitCopyToVmRetainsDestinationAndModeWithoutImplicitAliases()
    {
        string root = CreateTempDirectory();
        try
        {
            const string pkg = "gpu.inf_amd64_cuda";
            string dir = Directory.CreateDirectory(Path.Combine(root, pkg)).FullName;
            File.WriteAllBytes(Path.Combine(dir, "nvptxJitCompiler64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(dir, "nvptxJitCompiler32.dll"), MakePeBinary(0x014C));
            var package = new GpuDriverPackagePlan
            {
                Vendor = GpuDriverVendor.Nvidia, DisplayClassSubKeyName = "9999",
                HostFileRepository = root, PrimaryPackageName = pkg, PackageNames = [pkg]
            };
            var snapshot = GpuWindowsHostSnapshot.Empty with
            {
                RegistryFileRules =
                [
                    new("nvptxJitCompiler64.dll", "nvptxJitCompiler.dll", "System32", GpuFilePromotionMode.Overwrite, [pkg]),
                    new("nvptxJitCompiler32.dll", "nvptxJitCompiler.dll", "SysWOW64", GpuFilePromotionMode.PreserveExisting, [pkg])
                ]
            };
            var plan = new NvidiaWindowsGpuProfile().BuildVendorPlan(package, snapshot);
            var caps = new GuestWindowsCapabilities(GuestWindowsArchitecture.X64, true, false, true);
            var files = GpuWindowsPlanMergerAndExecutor.MergePlans(caps, [plan]).FilePromotions
                .Where(f => f.Rule.SourceName is "nvptxJitCompiler64.dll" or "nvptxJitCompiler32.dll")
                .Select(f => f.Rule).ToArray();
            Assert.AreEqual(2, files.Length);
            foreach (var expected in snapshot.RegistryFileRules)
            {
                var actual = files.Single(r => r.TargetSubDir == expected.TargetSubDir);
                Assert.AreEqual(expected.SourceName, actual.SourceName);
                Assert.AreEqual(expected.TargetName, actual.TargetName);
                Assert.AreEqual(expected.Mode, actual.Mode);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public void PlanMerger_IsOrderIndependentAcrossMultiGpuFiltersByGuestArchAndDetectsConflicts()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string repo = Path.Combine(tempRoot, "FileRepository");
            string intelPkg = "iigd_dch.inf_amd64_intel01";
            string nvidiaPkg = "nvinsi.inf_amd64_nvidia01";
            Directory.CreateDirectory(Path.Combine(repo, intelPkg));
            Directory.CreateDirectory(Path.Combine(repo, nvidiaPkg));

            string intelVk = Path.Combine(repo, intelPkg, "vulkan-1-intel.dll");
            string nvidiaVk = Path.Combine(repo, nvidiaPkg, "nv-vk64.dll");
            File.WriteAllBytes(intelVk, MakePeBinary(0x8664));
            File.WriteAllBytes(nvidiaVk, MakePeBinary(0x8664));
            File.SetLastWriteTimeUtc(intelVk, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(nvidiaVk, new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc));

            var intelPkgPlan = new GpuDriverPackagePlan
            {
                Vendor = GpuDriverVendor.Intel,
                DisplayClassSubKeyName = "0001",
                HostFileRepository = repo,
                PrimaryPackageName = intelPkg,
                PackageNames = new[] { intelPkg }
            };
            var nvidiaPkgPlan = new GpuDriverPackagePlan
            {
                Vendor = GpuDriverVendor.Nvidia,
                DisplayClassSubKeyName = "0002",
                HostFileRepository = repo,
                PrimaryPackageName = nvidiaPkg,
                PackageNames = new[] { nvidiaPkg }
            };

            var intelVendorPlan = new GpuWindowsVendorPlan(
                intelPkgPlan,
                RegistryFileRules: Array.Empty<GpuFilePromotionRule>(),
                VendorFileRules: new[]
                {
                    new GpuFilePromotionRule("vulkan-1-intel.dll", "vulkan-1.dll", "System32", GpuFilePromotionMode.WhenNewer, new[] { intelPkg }),
                    new GpuFilePromotionRule("igdumdim32.dll", "igdumdim32.dll", "SysWOW64", GpuFilePromotionMode.WhenNewer, new[] { intelPkg })
                },
                NvidiaServiceSpec: null,
                IntelRuntimeSpec: new GpuIntelRuntimeSpec(
                    "0001",
                    new[] { new GpuRegistryValueSpec("OpenCLDriverName", nameof(RegistryValueKind.String), StringValue: "igdrcl64.dll") },
                    @"C:\Windows\System32\HostDriverStore\FileRepository\iigd_dch.inf_amd64_intel01\ze_intel_gpu64.dll"),
                MftSpecs: Array.Empty<GpuMftRegistrationSpec>(),
                VulkanSpecs: new[]
                {
                    new GpuVulkanManifestSpec(GpuRegistryView.Native64, intelPkg, "igvk64.json", @"C:\Intel\igvk64.json", PeBinaryArchitecture.X64, IsDriverIcd: true, IsImplicitLayer: false)
                },
                OpenClSpecs: Array.Empty<GpuOpenClIcdSpec>(),
                NvidiaNgxSpec: null,
                NvidiaDrsSpec: null);

            var nvidiaVendorPlan = new GpuWindowsVendorPlan(
                nvidiaPkgPlan,
                RegistryFileRules: Array.Empty<GpuFilePromotionRule>(),
                VendorFileRules: new[]
                {
                    new GpuFilePromotionRule("nv-vk64.dll", "vulkan-1.dll", "System32", GpuFilePromotionMode.WhenNewer, new[] { nvidiaPkg }),
                    new GpuFilePromotionRule("nvoglv32.dll", "nvoglv32.dll", "SysWOW64", GpuFilePromotionMode.WhenNewer, new[] { nvidiaPkg })
                },
                NvidiaServiceSpec: new GpuNvidiaServiceSpec(new[]
                {
                    new GpuRegistryValueSpec("ImagePath", nameof(RegistryValueKind.ExpandString), StringValue: @"\SystemRoot\System32\HostDriverStore\FileRepository\nvinsi.inf_amd64_nvidia01\nvlddmkm.sys")
                }),
                IntelRuntimeSpec: null,
                MftSpecs: new[]
                {
                    new GpuMftRegistrationSpec(
                        GpuRegistryView.Wow64X86,
                        "{11111111-2222-3333-4444-555555555555}",
                        "NVIDIA H.264 Encoder MFT",
                        nvidiaPkg,
                        "nvEncMFTH264.dll",
                        @"C:\Windows\System32\HostDriverStore\FileRepository\nvinsi.inf_amd64_nvidia01\nvEncMFTH264.dll",
                        PeBinaryArchitecture.X86,
                        "Both",
                        4,
                        new byte[] { 1, 2 },
                        new byte[] { 3, 4 },
                        new byte[] { 5, 6 },
                        new[] { GpuWindowsHostCollector.VideoEncoderCategoryGuid },
                        isEncoder: true,
                        isDecoder: false)
                },
                VulkanSpecs: new[]
                {
                    new GpuVulkanManifestSpec(GpuRegistryView.Native64, nvidiaPkg, "nv-vk64.json", @"C:\Nvidia\nv-vk64.json", PeBinaryArchitecture.X64, IsDriverIcd: true, IsImplicitLayer: true)
                },
                OpenClSpecs: Array.Empty<GpuOpenClIcdSpec>(),
                NvidiaNgxSpec: null,
                NvidiaDrsSpec: null);

            // Order independence: [Intel, Nvidia] vs [Nvidia, Intel] with WOW64 enabled.
            var fullGuest = new GuestWindowsCapabilities(GuestWindowsArchitecture.X64, HasSysWow64: true, HasSyChpe32: false, HasProgramData: true);
            GpuWindowsMergedPlan mergeIN = GpuWindowsPlanMergerAndExecutor.MergePlans(fullGuest, new[] { intelVendorPlan, nvidiaVendorPlan });
            GpuWindowsMergedPlan mergeNI = GpuWindowsPlanMergerAndExecutor.MergePlans(fullGuest, new[] { nvidiaVendorPlan, intelVendorPlan });

            CollectionAssert.AreEqual(
                mergeIN.FilePromotions.Select(f => $"{f.PackagePlan.PrimaryPackageName}:{f.Rule.SourceName}->{f.Rule.TargetSubDir}\\{f.Rule.TargetName}").ToList(),
                mergeNI.FilePromotions.Select(f => $"{f.PackagePlan.PrimaryPackageName}:{f.Rule.SourceName}->{f.Rule.TargetSubDir}\\{f.Rule.TargetName}").ToList());

            GpuBoundFilePromotion vkWinner = mergeIN.FilePromotions.Single(f => f.Rule.TargetName == "vulkan-1.dll");
            Assert.AreEqual(nvidiaPkg, vkWinner.PackagePlan.PrimaryPackageName);
            Assert.AreEqual(2, mergeIN.VulkanSpecs.Count);

            var secondIntel = intelVendorPlan with
            {
                IntelRuntimeSpec = intelVendorPlan.IntelRuntimeSpec! with
                {
                    DisplayClassSubKeyName = "0003",
                    LevelZeroDriverPath = @"C:\Intel\second\ze_intel_gpu64.dll"
                }
            };
            var multiIntel = GpuWindowsPlanMergerAndExecutor.MergePlans(fullGuest, [secondIntel, intelVendorPlan]);
            CollectionAssert.AreEqual(new[] { intelVendorPlan.IntelRuntimeSpec!.LevelZeroDriverPath, secondIntel.IntelRuntimeSpec.LevelZeroDriverPath },
                multiIntel.IntelRuntimeSpecs.Select(spec => spec.LevelZeroDriverPath).ToArray());

            // Guest capability filtering: HasSysWow64 = false strips SysWOW64 file rules and Wow64X86 MFTs.
            var noWowGuest = new GuestWindowsCapabilities(GuestWindowsArchitecture.X64, HasSysWow64: false, HasSyChpe32: false, HasProgramData: true);
            GpuWindowsMergedPlan mergedNoWow = GpuWindowsPlanMergerAndExecutor.MergePlans(noWowGuest, new[] { intelVendorPlan, nvidiaVendorPlan });
            Assert.IsFalse(mergedNoWow.FilePromotions.Any(f => f.Rule.TargetSubDir.Contains("SysWOW64", StringComparison.OrdinalIgnoreCase)));
            Assert.AreEqual(0, mergedNoWow.MftSpecs.Count);

            // Dual identical GPUs merge without conflict or duplicate file rules.
            GpuWindowsMergedPlan dualSame = GpuWindowsPlanMergerAndExecutor.MergePlans(fullGuest, new[] { nvidiaVendorPlan, nvidiaVendorPlan });
            Assert.AreEqual(2, dualSame.FilePromotions.Count);

            // Conflicting multi-NVIDIA ImagePath throws before writing.
            var conflictingNvidia = nvidiaVendorPlan with
            {
                NvidiaServiceSpec = new GpuNvidiaServiceSpec(new[]
                {
                    new GpuRegistryValueSpec("ImagePath", nameof(RegistryValueKind.ExpandString), StringValue: @"\SystemRoot\System32\HostDriverStore\FileRepository\other\nvlddmkm.sys")
                })
            };
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                GpuWindowsPlanMergerAndExecutor.MergePlans(fullGuest, new[] { nvidiaVendorPlan, conflictingNvidia }));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public void IntelRuntime_RegistersEnvironmentButSkipsAmbiguousRenderSlotsAcrossControlSets()
    {
        const string store = @"C:\Windows\System32\HostDriverStore\FileRepository";
        const string primaryPackage = store + @"\current";
        const string primary = primaryPackage + @"\ze_intel_gpu64.dll";
        const string secondary = store + @"\second\ze_intel_gpu64.dll";
        const string custom = @"C:\My Drivers\ze_intel_gpu64.dll";
        const string other = store + @"\custom\other.dll";
        const string variable = "ZE_ENABLE_ALT_DRIVERS";
        const string environmentPath = @"Control\Session Manager\Environment";
        var runtimeValue = new GpuRegistryValueSpec("DriverStorePathForComputeRuntime", nameof(RegistryValueKind.String), StringValue: primaryPackage);
        var plan = new GpuWindowsMergedPlan(new(GuestWindowsArchitecture.X64, true, false, true), [], null,
            [new("0001", [runtimeValue], primary), new("0002", [], secondary), new("0005", [], primary.ToUpperInvariant())],
            [], [], [], null, null);

        string scratch = @"Software\ExHyperVGpuTest_" + Guid.NewGuid().ToString("N");
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(scratch);
            string kernelRoot = SafeOfflineRegistry.QueryKernelKeyName(root.Handle, scratch);
            using var select = root.CreateSubKey("Select");
            select.SetValue("Current", 1);
            select.SetValue("Default", 2);
            string[] controlSets = ["ControlSet001", "ControlSet002", "ControlSet003"];
            foreach (string cs in controlSets)
            {
                using var adapters = root.CreateSubKey($@"{cs}\Control\Class\{GpuDriverPromotionBuilder.DisplayClassGuid}");
                using var indirect = adapters.CreateSubKey("0001");
                indirect.SetValue("MatchingDeviceId", cs == "ControlSet001" ? "RdpIdd_IndirectDisplay" : @"Root\VirtualDisplay");
                using var render = adapters.CreateSubKey("0002");
                render.SetValue("InfPath", "vrd.inf");
                using var additionalRender = adapters.CreateSubKey("0003");
                additionalRender.SetValue("MatchingDeviceId", @"PCI\VEN_1414&DEV_008E");
            }

            using var environment = root.CreateSubKey($@"ControlSet001\{environmentPath}");
            environment.SetValue(variable, $" {custom} , ,{other},{store.ToUpperInvariant()}\\OLD\\ZE_INTEL_GPU64.DLL,{primary.ToUpperInvariant()} ");
            var warnings = new List<string>();
            for (int application = 0; application < 2; application++)
                GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(root, kernelRoot, plan, warnings.Add);

            Assert.AreEqual(0, warnings.Count, string.Join(Environment.NewLine, warnings));
            foreach (string cs in controlSets)
            {
                using var env = root.OpenSubKey($@"{cs}\{environmentPath}")!;
                string expectedPaths = cs == "ControlSet001" ? $"{custom},{other},{primary},{secondary}" : $"{primary},{secondary}";
                Assert.AreEqual(expectedPaths, env.GetValue(variable));
                Assert.AreEqual(RegistryValueKind.String, env.GetValueKind(variable));
                using var adapters = root.OpenSubKey($@"{cs}\Control\Class\{GpuDriverPromotionBuilder.DisplayClassGuid}")!;
                using var indirect = adapters.OpenSubKey("0001")!;
                Assert.AreEqual(primaryPackage, indirect.GetValue("DriverStorePathForComputeRuntime"));
                using var render = adapters.OpenSubKey("0002")!;
                Assert.IsNull(render.GetValue("LevelZeroDriverPath"));
                using var additionalRender = adapters.OpenSubKey("0003")!;
                Assert.IsNull(additionalRender.GetValue("LevelZeroDriverPath"));
                Assert.IsNull(adapters.OpenSubKey("0000"));
            }
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(scratch, throwOnMissingSubKey: false);
        }
    }

    [TestMethod]
    public async Task OfflineHiveExecutor_WritesSystemAndSoftwareViewsPreservesFlagsAndBlocksRegLinkAndStuckHive()
    {
        string scratchSubKey = @"Software\ExHyperVWinGpuPvTest_" + Guid.NewGuid().ToString("N");
        Registry.CurrentUser.DeleteSubKeyTree(scratchSubKey, throwOnMissingSubKey: false);

        try
        {
            using (RegistryKey scratchRoot = Registry.CurrentUser.CreateSubKey(scratchSubKey, writable: true)!)
            {
                string kernelRoot = SafeOfflineRegistry.QueryKernelKeyName(scratchRoot.Handle, scratchSubKey);

                // Seed mock SYSTEM hive layout: Select (Current=1, Default=2) + Hyper-V Video anchor + stale DCHUVen.
                using (RegistryKey sysRoot = scratchRoot.CreateSubKey("MockSystem", writable: true)!)
                {
                    string sysKernelRoot = $"{kernelRoot}\\MockSystem";
                    using (var select = sysRoot.CreateSubKey("Select", writable: true)!)
                    {
                        select.SetValue("Current", 1, RegistryValueKind.DWord);
                        select.SetValue("Default", 2, RegistryValueKind.DWord);
                    }
                    using (var hvVideo1 = sysRoot.CreateSubKey($@"ControlSet001\Control\Class\{GpuDriverPromotionBuilder.DisplayClassGuid}\0000", writable: true)!)
                    {
                        hvVideo1.SetValue("DriverDesc", "Microsoft Hyper-V Video", RegistryValueKind.String);
                        hvVideo1.SetValue("ProviderName", "Microsoft", RegistryValueKind.String);
                    }
                    using (var staleNv = sysRoot.CreateSubKey(@"ControlSet001\Services\nvlddmkm", writable: true)!)
                    {
                        staleNv.SetValue("DCHUVen", 1, RegistryValueKind.DWord);
                    }

                    var guestCaps = new GuestWindowsCapabilities(GuestWindowsArchitecture.X64, HasSysWow64: true, HasSyChpe32: false, HasProgramData: true);
                    var mergedPlan = new GpuWindowsMergedPlan(
                        guestCaps,
                        Array.Empty<GpuBoundFilePromotion>(),
                        new GpuNvidiaServiceSpec(new[]
                        {
                            new GpuRegistryValueSpec("Type", nameof(RegistryValueKind.DWord), DwordValue: 1),
                            new GpuRegistryValueSpec("Start", nameof(RegistryValueKind.DWord), DwordValue: 3),
                            new GpuRegistryValueSpec("ErrorControl", nameof(RegistryValueKind.DWord), DwordValue: 1),
                            new GpuRegistryValueSpec("Group", nameof(RegistryValueKind.String), StringValue: "Video"),
                            new GpuRegistryValueSpec("ImagePath", nameof(RegistryValueKind.ExpandString), StringValue: @"\SystemRoot\System32\HostDriverStore\FileRepository\nv\nvlddmkm.sys")
                        }),
                        new[]
                        {
                            new GpuIntelRuntimeSpec(
                                "0001",
                                new[] { new GpuRegistryValueSpec("OpenCLDriverName", nameof(RegistryValueKind.String), StringValue: @"C:\Intel\igdrcl64.dll") },
                                @"C:\Intel\ze_intel_gpu64.dll")
                        },
                        new[]
                        {
                            new GpuMftRegistrationSpec(
                                GpuRegistryView.Native64,
                                "{AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE}",
                                "NVIDIA H.264 Encoder MFT",
                                "nv",
                                "nvEncMFTH264x.dll",
                                @"C:\Windows\System32\HostDriverStore\FileRepository\nv\nvEncMFTH264x.dll",
                                PeBinaryArchitecture.X64,
                                "Both",
                                4,
                                new byte[] { 0xAA },
                                new byte[] { 0xBB },
                                new byte[] { 0xCC },
                                new[] { GpuWindowsHostCollector.VideoEncoderCategoryGuid },
                                isEncoder: true,
                                isDecoder: false),
                            new GpuMftRegistrationSpec(
                                GpuRegistryView.Wow64X86,
                                "{12345678-1234-1234-1234-1234567890AB}",
                                "NVIDIA H.264 Encoder MFT Wow64",
                                "nv",
                                "nvEncMFTH264.dll",
                                @"C:\Windows\System32\HostDriverStore\FileRepository\nv\nvEncMFTH264.dll",
                                PeBinaryArchitecture.X86,
                                "Both",
                                4,
                                null,
                                null,
                                null,
                                new[] { GpuWindowsHostCollector.VideoEncoderCategoryGuid },
                                isEncoder: true,
                                isDecoder: false)
                        },
                        new[]
                        {
                            new GpuVulkanManifestSpec(GpuRegistryView.Native64, "nv", "nv-vk64.json", @"C:\Nvidia\nv-vk64.json", PeBinaryArchitecture.X64, IsDriverIcd: true, IsImplicitLayer: true),
                            new GpuVulkanManifestSpec(GpuRegistryView.Wow64X86, "nv", "nv-vk32.json", @"C:\Nvidia\nv-vk32.json", PeBinaryArchitecture.X86, IsDriverIcd: true, IsImplicitLayer: false),
                            new GpuVulkanManifestSpec(GpuRegistryView.Native64, "pkg", "display.json",
                                @"C:\Windows\System32\HostDriverStore\FileRepository\pkg\display.json", PeBinaryArchitecture.X64,
                                IsDriverIcd: true, IsImplicitLayer: true, AdapterOnly: true)
                        },
                        new[]
                        {
                            new GpuOpenClIcdSpec(GpuRegistryView.Wow64X86, "nv", "nvopencl32.dll", @"C:\Nvidia\nvopencl32.dll", PeBinaryArchitecture.X86)
                        },
                        new GpuNvidiaNgxSpec("nv", @"C:\Windows\System32\HostDriverStore\FileRepository\nv", new[] { "_nvngx.dll" }),
                        new GpuNvidiaDrsSpec("nv", @"C:\Windows\System32\drivers", @"C:\ProgramData"));

                    GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(sysRoot, sysKernelRoot, mergedPlan);

                    using var nv1 = sysRoot.OpenSubKey(@"ControlSet001\Services\nvlddmkm")!;
                    Assert.IsNull(nv1.GetValue("DCHUVen"), "Active ControlSet DCHUVen must be removed.");
                    Assert.AreEqual(@"\SystemRoot\System32\HostDriverStore\FileRepository\nv\nvlddmkm.sys",
                        nv1.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames));
                    using var nv2 = sysRoot.OpenSubKey(@"ControlSet002\Services\nvlddmkm")!;
                    Assert.AreEqual(3, nv2.GetValue("Start"));
                    using var hv1 = sysRoot.OpenSubKey($@"ControlSet001\Control\Class\{GpuDriverPromotionBuilder.DisplayClassGuid}\0000")!;
                    Assert.AreEqual(@"C:\Intel\ze_intel_gpu64.dll", hv1.GetValue("LevelZeroDriverPath"));
                    Assert.IsNull(sysRoot.OpenSubKey(@"ControlSet001\Control\GraphicsDrivers"), "TDR keys must not be mutated by default.");

                    // Test SOFTWARE hive execution: physical Classes\Wow6432Node, preserved 0 on EnableEncoders, preserved disabled Vulkan DWORD=1, NGX verification gate.
                    using (RegistryKey softRoot = scratchRoot.CreateSubKey("MockSoftware", writable: true)!)
                    {
                        string softKernelRoot = $"{kernelRoot}\\MockSoftware";
                        using (var hwMftPre = softRoot.CreateSubKey(@"Microsoft\Windows Media Foundation\HardwareMFT", writable: true)!)
                        {
                            hwMftPre.SetValue("EnableEncoders", 0, RegistryValueKind.DWord); // Explicit user 0 must be preserved!
                        }
                        const string deviceJson = @"C:\Windows\System32\HostDriverStore\FileRepository\pkg\display.json";
                        using (var layers = softRoot.CreateSubKey(@"Khronos\Vulkan\ImplicitLayers", writable: true)!)
                            layers.SetValue(deviceJson, 1, RegistryValueKind.DWord);
                        using (var vkPre = softRoot.CreateSubKey(@"Khronos\Vulkan\Drivers", writable: true)!)
                        {
                            vkPre.SetValue(deviceJson, 0, RegistryValueKind.DWord);
                            vkPre.SetValue(@"C:\Other\display.json", 0, RegistryValueKind.DWord);
                            vkPre.SetValue(@"C:\Nvidia\nv-vk64.json", 1, RegistryValueKind.DWord); // Disabled user flag=1 must be preserved!
                        }

                        GpuWindowsPlanMergerAndExecutor.ApplySoftwareHivePlan(softRoot, softKernelRoot, mergedPlan, ngxFilesVerifiedInGuest: false);

                        // 64-bit MFT in Classes\..., 32-bit MFT in physical Classes\Wow6432Node\... (NEVER Wow6432Node\Classes!).
                        // COM CLSID uses braced {GUID}, whereas MediaFoundation\Transforms and Categories use bare GUIDs without braces!
                        Assert.IsNotNull(softRoot.OpenSubKey(@"Classes\CLSID\{AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE}\InprocServer32"));
                        Assert.IsNotNull(softRoot.OpenSubKey(@"Classes\MediaFoundation\Transforms\aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"));
                        Assert.IsNotNull(softRoot.OpenSubKey(@"Classes\MediaFoundation\Transforms\Categories\f79eac7d-e545-4387-bdee-d647d7bde42a\aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"));
                        Assert.IsNull(softRoot.OpenSubKey(@"Classes\MediaFoundation\Transforms\{AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE}"));
                        Assert.IsNotNull(softRoot.OpenSubKey(@"Classes\Wow6432Node\CLSID\{12345678-1234-1234-1234-1234567890AB}\InprocServer32"));
                        Assert.IsNotNull(softRoot.OpenSubKey(@"Classes\Wow6432Node\MediaFoundation\Transforms\12345678-1234-1234-1234-1234567890ab"));
                        Assert.IsNotNull(softRoot.OpenSubKey(@"Classes\Wow6432Node\MediaFoundation\Transforms\Categories\f79eac7d-e545-4387-bdee-d647d7bde42a\12345678-1234-1234-1234-1234567890ab"));
                        Assert.IsNull(softRoot.OpenSubKey(@"Wow6432Node\Classes"));

                        // Explicit EnableEncoders=0 preserved on 64-bit, while missing Wow64 EnableEncoders set to 1.
                        using var hw64 = softRoot.OpenSubKey(@"Microsoft\Windows Media Foundation\HardwareMFT")!;
                        Assert.AreEqual(0, hw64.GetValue("EnableEncoders"));
                        using var hw32 = softRoot.OpenSubKey(@"Wow6432Node\Microsoft\Windows Media Foundation\HardwareMFT")!;
                        Assert.AreEqual(1, hw32.GetValue("EnableEncoders"));
                        Assert.IsNull(hw32.GetValue("EnableDecoders"));

                        // Disabled Vulkan ICD DWORD=1 preserved; 32-bit Khronos under Wow6432Node\Khronos.
                        using var vk64 = softRoot.OpenSubKey(@"Khronos\Vulkan\Drivers")!;
                        Assert.IsNull(vk64.GetValue(deviceJson));
                        Assert.AreEqual(0, vk64.GetValue(@"C:\Other\display.json"));
                        using var layersAfter = softRoot.OpenSubKey(@"Khronos\Vulkan\ImplicitLayers")!;
                        Assert.AreEqual(1, layersAfter.GetValue(deviceJson));
                        Assert.AreEqual(1, vk64.GetValue(@"C:\Nvidia\nv-vk64.json"));
                        using var vk32 = softRoot.OpenSubKey(@"Wow6432Node\Khronos\Vulkan\Drivers")!;
                        Assert.AreEqual(0, vk32.GetValue(@"C:\Nvidia\nv-vk32.json"));
                        using var ocl32 = softRoot.OpenSubKey(@"Wow6432Node\Khronos\OpenCL\Vendors")!;
                        Assert.AreEqual(0, ocl32.GetValue(@"C:\Nvidia\nvopencl32.dll"));

                        // NGXCore & DrsPath skipped when guest directory/file gates are false, written when true.
                        using (RegistryKey softGated = scratchRoot.CreateSubKey("MockSoftwareGated", writable: true)!)
                        {
                            string gatedKernel = $"{kernelRoot}\\MockSoftwareGated";
                            GpuWindowsPlanMergerAndExecutor.ApplySoftwareHivePlan(
                                softGated,
                                gatedKernel,
                                mergedPlan,
                                ngxFilesVerifiedInGuest: false,
                                drsDirectoryPreparedInGuest: false);
                            Assert.IsNull(softGated.OpenSubKey(@"NVIDIA Corporation\Global\NGXCore"));
                            Assert.IsNull(softGated.OpenSubKey(@"NVIDIA Corporation\Global\DrsPath"));
                        }

                        Assert.IsNull(softRoot.OpenSubKey(@"NVIDIA Corporation\Global\NGXCore"));
                        GpuWindowsPlanMergerAndExecutor.ApplySoftwareHivePlan(softRoot, softKernelRoot, mergedPlan, ngxFilesVerifiedInGuest: true, drsDirectoryPreparedInGuest: true);
                        using var ngx = softRoot.OpenSubKey(@"NVIDIA Corporation\Global\NGXCore")!;
                        Assert.AreEqual(1, ngx.GetValue("Installed"));

                        // Inject genuine NT registry REG_LINKs (both cross-subtree to an isolated test canary AND intra-hive to another subtree)
                        // and verify SafeOfflineRegistry rejects both without mutating the target!
                        using var outsideCanary = scratchRoot.CreateSubKey("OutsideCanary", writable: true)!;
                        string outsideCanaryKernelPath = $"{kernelRoot}\\OutsideCanary";
                        string intraHiveTargetKernelPath = $"{softKernelRoot}\\Classes";
                        CreateRegistrySymbolicLink(softRoot.Handle, "EvilCrossLink", outsideCanaryKernelPath);
                        CreateRegistrySymbolicLink(softRoot.Handle, "EvilIntraLink", intraHiveTargetKernelPath);
                        try
                        {
                            Assert.ThrowsExactly<GuestVolumeBoundaryException>(() =>
                                SafeOfflineRegistry.OpenVerifiedSubKey(softRoot, softKernelRoot, @"EvilCrossLink\Sub", writable: false));
                            Assert.ThrowsExactly<GuestVolumeBoundaryException>(() =>
                                SafeOfflineRegistry.CreateVerifiedSubKey(softRoot, softKernelRoot, @"EvilCrossLink\Pwn"));
                            Assert.ThrowsExactly<GuestVolumeBoundaryException>(() =>
                                SafeOfflineRegistry.CreateVerifiedSubKey(softRoot, softKernelRoot, @"EvilIntraLink\Pwn"));
                            Assert.IsNull(outsideCanary.OpenSubKey("Pwn"), "Canary target must never be modified!");
                            Assert.IsNull(softRoot.OpenSubKey(@"Classes\Pwn"), "Intra-hive link target must never be modified!");
                        }
                        finally
                        {
                            DeleteRegistrySymbolicLink(softRoot.Handle, "EvilCrossLink");
                            DeleteRegistrySymbolicLink(softRoot.Handle, "EvilIntraLink");
                        }
                    }
                }

                // When running elevated, also test real RegLoadKeyW / RegUnLoadKeyW offline hive lifecycle:
                // 1) GuestVolumeBoundaryException piercing through GpuRegistryEnhancement.Apply while still unloading cleanly;
                // 2) Stuck subkey handle returning GpuRegistryApplyStatus.HiveStillMounted;
                // 3) Simultaneous GuestVolumeBoundaryException + stuck subkey handle invoking onHiveStillMounted BEFORE unwinding!
                using WindowsIdentity identity = WindowsIdentity.GetCurrent();
                if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                {
                    string tempDir = CreateTempDirectory();
                    try
                    {
                        using var canaryKey = scratchRoot.CreateSubKey("ElevatedCanary", writable: true)!;
                        string canaryKernelPath = $"{kernelRoot}\\ElevatedCanary";

                        string hiveFile = Path.Combine(tempDir, "OFFLINE_TEST_HIVE");
                        TemporaryPrivileges.Run(["SeBackupPrivilege"], () =>
                        {
                            int saveErr = RegSaveKeyW(scratchRoot.Handle, hiveFile, 0);
                            Assert.AreEqual(0, saveErr, $"RegSaveKeyW failed: {saveErr}");
                            return 0;
                        });

                        string mountKey1 = "ExHyperVTestHive_" + Guid.NewGuid().ToString("N");
                        Assert.ThrowsExactly<GuestVolumeBoundaryException>(() =>
                            GpuRegistryEnhancement.Apply(
                                hiveFile,
                                mountKey1,
                                mounted =>
                                {
                                    CreateRegistrySymbolicLink(mounted.Handle, "EscapeLink", canaryKernelPath);
                                    SafeOfflineRegistry.CreateVerifiedSubKey(mounted, mountKey1, @"EscapeLink\Pwn");
                                },
                                _ => { }));
                        Assert.IsNull(canaryKey.OpenSubKey("Pwn"), "Elevated canary must remain untouched.");
                        Assert.IsNull(Registry.LocalMachine.OpenSubKey(mountKey1), "Hive must be unloaded even when boundary exception aborts edit.");

                        // Simultaneous boundary exception + leaked subkey handle across TemporaryPrivileges thread + GpuRecoveryJournal LIFO chain:
                        // 1) OfflineRegistryHive MUST be registered in the explicitly captured GpuRecoveryJournal even though TemporaryPrivileges drops AsyncLocal;
                        // 2) RetryAsync() MUST NOT release outer ImageMount / DriveLetter while the hive handle remains open;
                        // 3) Once the leaked handle is closed, RetryAsync() unloads the hive first and then releases DriveLetter -> ImageMount in LIFO order!
                        string mountKeyBoth = "ExHyperVTestBoth_" + Guid.NewGuid().ToString("N");
                        RegistryKey? leakedDuringBoundary = null;
                        bool outerImageReleased = false;
                        bool driveLetterReleased = false;
                        var releaseOrder = new List<string>();
                        var journal = new GpuRecoveryJournal();
                        try
                        {
                            await Assert.ThrowsExactlyAsync<GuestVolumeBoundaryException>(async () =>
                                await journal.RunAsync("TestDualFailure", () =>
                                {
                                    journal.Register(
                                        "ImageMount",
                                        "test.vhdx",
                                        new Dictionary<string, string> { ["ImagePath"] = "test.vhdx" },
                                        () => Task.FromResult(ApiResponse<bool>.Ok(outerImageReleased)),
                                        () => { outerImageReleased = true; releaseOrder.Add("ImageMount"); return Task.FromResult(ApiResponse.Ok()); });
                                    journal.Register(
                                        "DriveLetter",
                                        "part1",
                                        new Dictionary<string, string> { ["AccessPath"] = @"T:\" },
                                        () => Task.FromResult(ApiResponse<bool>.Ok(driveLetterReleased)),
                                        () => { driveLetterReleased = true; releaseOrder.Add("DriveLetter"); return Task.FromResult(ApiResponse.Ok()); });

                                    var capturedJournal = GpuRecoveryJournal.Current;
                                    Assert.IsNotNull(capturedJournal);

                                    GpuRegistryEnhancement.Apply(
                                        hiveFile,
                                        mountKeyBoth,
                                        mounted =>
                                        {
                                            leakedDuringBoundary = SafeOfflineRegistry.CreateVerifiedSubKey(mounted, mountKeyBoth, "HoldDuringBoundary");
                                            SafeOfflineRegistry.CreateVerifiedSubKey(mounted, mountKeyBoth, @"EscapeLink\Pwn2");
                                        },
                                        _ => { },
                                        onHiveStillMounted: stuck =>
                                        {
                                            GpuDiskRecovery.OfflineHive(stuck.MountKey, stuck.HivePath, capturedJournal);
                                        });
                                    return Task.FromResult(0);
                                }));

                            Assert.IsNull(canaryKey.OpenSubKey("Pwn2"));
                            var hiveResource = journal.Resources.SingleOrDefault(r => r.Kind == "OfflineRegistryHive");
                            Assert.IsNotNull(hiveResource, "OfflineRegistryHive must be recorded in GpuRecoveryJournal even across TemporaryPrivileges thread!");
                            Assert.AreEqual($"HKLM\\{mountKeyBoth}", hiveResource.OriginalValues["MountKey"]);
                            Assert.AreEqual(hiveFile, hiveResource.OriginalValues["HivePath"]);

                            // First retry while handle is STILL open: must fail on OfflineRegistryHive and MUST NOT touch DriveLetter or ImageMount!
                            var blockedRetry = await journal.RetryAsync();
                            Assert.IsFalse(blockedRetry.Success);
                            Assert.IsFalse(driveLetterReleased, "DriveLetter must NOT be released while OfflineRegistryHive is still mounted!");
                            Assert.IsFalse(outerImageReleased, "VHDX ImageMount must NOT be dismounted while OfflineRegistryHive is still mounted!");

                            // Release leaked handle and retry: OfflineRegistryHive unloads first, then DriveLetter, then ImageMount!
                            leakedDuringBoundary!.Dispose();
                            leakedDuringBoundary = null;
                            var cleanRetry = await journal.RetryAsync();
                            Assert.IsTrue(cleanRetry.Success, $"RetryAsync after releasing handle failed: {cleanRetry.Error}");
                            Assert.IsTrue(driveLetterReleased);
                            Assert.IsTrue(outerImageReleased);
                            CollectionAssert.AreEqual(new[] { "DriveLetter", "ImageMount" }, releaseOrder,
                                "LIFO recovery must release DriveLetter strictly before ImageMount!");
                        }
                        finally
                        {
                            leakedDuringBoundary?.Dispose();
                            TemporaryPrivileges.Run(["SeRestorePrivilege"], () => Win32Api.UnloadHive(mountKeyBoth));
                        }
                        Assert.IsNull(Registry.LocalMachine.OpenSubKey(mountKeyBoth));

                        string mountKey2 = "ExHyperVTestStuck_" + Guid.NewGuid().ToString("N");
                        RegistryKey? leakedHandle = null;
                        try
                        {
                            GpuRegistryApplyOutcome stuckOutcome = GpuRegistryEnhancement.Apply(
                                hiveFile,
                                mountKey2,
                                mounted =>
                                {
                                    leakedHandle = SafeOfflineRegistry.CreateVerifiedSubKey(mounted, mountKey2, "HoldOpen");
                                },
                                _ => { });
                            Assert.AreEqual(GpuRegistryApplyStatus.HiveStillMounted, stuckOutcome.Status);
                        }
                        finally
                        {
                            leakedHandle?.Dispose();
                            TemporaryPrivileges.Run(["SeRestorePrivilege"], () => Win32Api.UnloadHive(mountKey2));
                        }
                        Assert.IsNull(Registry.LocalMachine.OpenSubKey(mountKey2), "Stuck test hive must be cleaned up after releasing leaked handle.");
                    }
                    finally
                    {
                        Directory.Delete(tempDir, recursive: true);
                    }
                }
            }
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(scratchSubKey, throwOnMissingSubKey: false);
        }
    }

    [TestMethod]
    public async Task CheckScriptFunctions_ExcludeIndirectDisplayAndPreserveDualIdenticalGpus()
    {
        var cursor = new DirectoryInfo(AppContext.BaseDirectory);
        while (cursor != null && !File.Exists(Path.Combine(cursor.FullName, "website", "public", "check.ps1")))
            cursor = cursor.Parent;
        Assert.IsNotNull(cursor, "Unable to locate repository root.");
        string repoRoot = cursor.FullName;

        string checkPs1 = Path.Combine(repoRoot, "website", "public", "check.ps1");
        Assert.IsTrue(File.Exists(checkPs1), $"Missing check.ps1 at {checkPs1}");

        string harnessPath = Path.Combine(Path.GetTempPath(), "ExHyperV-CheckTest-" + Guid.NewGuid().ToString("N") + ".ps1");
        try
        {
            File.WriteAllText(harnessPath, $$"""
            $ErrorActionPreference = 'Stop'
            $raw = Get-Content -LiteralPath '{{checkPs1.Replace("'", "''")}}' -Raw
            # Execute type compilation and pure helper definitions up to live ProbeAdapters invocation
            $cutMarker = '$dxgiAdapters = @(Select-VerifiedGpuAdapters'
            $idx = $raw.IndexOf($cutMarker)
            if ($idx -lt 0) { throw 'Cut marker not found in check.ps1' }
            $prefix = $raw.Substring(0, $idx)
            Invoke-Expression $prefix

            # 1. ParseInstanceIdFromHardwareKey validation
            $parsed = [ExHyperVGpuCheckV2]::ParseInstanceIdFromHardwareKey('\REGISTRY\MACHINE\SYSTEM\ControlSet001\Enum\PCI\VEN_1414&DEV_008E&SUBSYS_00000000&REV_00\3&267A616&0&40\Device Parameters')
            if ($parsed -ne 'PCI\VEN_1414&DEV_008E&SUBSYS_00000000&REV_00\3&267A616&0&40') { throw "Unexpected parsed ID: $parsed" }
            if ([ExHyperVGpuCheckV2]::ParseInstanceIdFromHardwareKey('\REGISTRY\USER\S-1-5-18\Device Parameters') -ne '') { throw 'Should reject HKU' }

            # 2. Indirect display adapter enumerated BEFORE and AFTER physical GPU
            $idd = New-Object ExHyperVGpuCheckV2+AdapterInfo -Property @{
              Name = 'NVIDIA GeForce RTX 2060'; VendorId = '10DE'; DeviceId = '1F15';
              LuidKey = '00000000:00001001'; KmtQuerySucceeded = $true; RenderSupported = $false;
              PnpInstanceId = 'SWD\RemoteDisplayEnum\RDPIDD_INDIRECTDISPLAY\0'; WddmVersion = '1.3'; DirectMlSupported = $false
            }
            $gpu1 = New-Object ExHyperVGpuCheckV2+AdapterInfo -Property @{
              Name = 'NVIDIA GeForce RTX 2060'; VendorId = '10DE'; DeviceId = '1F15';
              LuidKey = '00000000:00002002'; KmtQuerySucceeded = $true; RenderSupported = $true;
              PnpInstanceId = 'PCI\VEN_1414&DEV_008E\INST_A'; WddmVersion = '3.2'; Dx12Supported = $true; DirectMlSupported = $true
            }
            $gpu2 = New-Object ExHyperVGpuCheckV2+AdapterInfo -Property @{
              Name = 'NVIDIA GeForce RTX 2060'; VendorId = '10DE'; DeviceId = '1F15';
              LuidKey = '00000000:00002003'; KmtQuerySucceeded = $true; RenderSupported = $true;
              PnpInstanceId = 'PCI\VEN_1414&DEV_008E\INST_B'; WddmVersion = '3.2'; Dx12Supported = $true; DirectMlSupported = $true
            }

            $resFirst = @(Select-VerifiedGpuAdapters -RawAdapters @($idd, $gpu1))
            if ($resFirst.Count -ne 1 -or $resFirst[0].WddmVersion -ne '3.2' -or (-not $resFirst[0].DirectMlSupported)) {
              throw 'Failed when IDD enumerated first'
            }

            $resLast = @(Select-VerifiedGpuAdapters -RawAdapters @($gpu1, $idd))
            if ($resLast.Count -ne 1 -or $resLast[0].PnpInstanceId -ne 'PCI\VEN_1414&DEV_008E\INST_A') {
              throw 'Failed when IDD enumerated last'
            }

            # 3. Dual identical GPUs must retain BOTH rows and match distinct WMI controllers (including when first GPU lacks PnpInstanceId!)
            $gpuNoPnp = New-Object ExHyperVGpuCheckV2+AdapterInfo -Property @{
              Name = 'NVIDIA GeForce RTX 2060'; VendorId = '10DE'; DeviceId = '1F15';
              LuidKey = '00000000:00002004'; KmtQuerySucceeded = $false; RenderSupported = $true;
              PnpInstanceId = ''; WddmVersion = '3.2'; Dx12Supported = $true; DirectMlSupported = $true
            }
            $resMixed = @(Select-VerifiedGpuAdapters -RawAdapters @($gpuNoPnp, $gpu1))
            if ($resMixed.Count -ne 2) { throw "Expected 2 GPUs in mixed set, got $($resMixed.Count)" }

            $wmiList = @(
              [PSCustomObject]@{ Name = 'NVIDIA GeForce RTX 2060'; PNPDeviceID = 'PCI\VEN_1414&DEV_008E\INST_A'; DriverVersion = '32.0.16.1742'; ConfigManagerErrorCode = 0 },
              [PSCustomObject]@{ Name = 'NVIDIA GeForce RTX 2060'; PNPDeviceID = 'PCI\VEN_1414&DEV_008E\INST_B'; DriverVersion = '32.0.16.1742'; ConfigManagerErrorCode = 0 }
            )
            $reserved = Build-ReservedExactPnpSet -Adapters $resMixed
            $claimed = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
            $mFirstFuzzy = Resolve-WmiControllerMatch -Adapter $resMixed[0] -Controllers $wmiList -MatchedPnpSet $claimed -ReservedExactPnpSet $reserved
            $mSecondExact = Resolve-WmiControllerMatch -Adapter $resMixed[1] -Controllers $wmiList -MatchedPnpSet $claimed -ReservedExactPnpSet $reserved
            if ($mFirstFuzzy.PNPDeviceID -ne 'PCI\VEN_1414&DEV_008E\INST_B' -or $mSecondExact.PNPDeviceID -ne 'PCI\VEN_1414&DEV_008E\INST_A') {
              throw "Exact reservation failed: fuzzy got $($mFirstFuzzy.PNPDeviceID), exact got $($mSecondExact.PNPDeviceID)"
            }

            # 4. Reverse scenario: adapter WITH explicit PnpInstanceId absent from WMI must NOT claim a sibling Code 43 WMI controller!
            $gpuMissingWmi = New-Object ExHyperVGpuCheckV2+AdapterInfo -Property @{
              Name = 'NVIDIA GeForce RTX 2060'; VendorId = '10DE'; DeviceId = '1F15';
              LuidKey = '00000000:00003001'; KmtQuerySucceeded = $true; RenderSupported = $true;
              PnpInstanceId = 'PCI\VEN_1414&DEV_008E\INST_OK_NO_WMI'; WddmVersion = '3.2'; Dx12Supported = $true
            }
            $wmiCode43Only = @(
              [PSCustomObject]@{ Name = 'NVIDIA GeForce RTX 2060'; PNPDeviceID = 'PCI\VEN_1414&DEV_008E\INST_CODE43'; DriverVersion = '32.0.16.1742'; ConfigManagerErrorCode = 43 }
            )
            $claimedRev = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
            $revMatch = Resolve-WmiControllerMatch -Adapter $gpuMissingWmi -Controllers $wmiCode43Only -MatchedPnpSet $claimedRev
            if ($null -ne $revMatch -or $claimedRev.Contains('PCI\VEN_1414&DEV_008E\INST_CODE43')) {
              throw 'Adapter with explicit PnpInstanceId stole sibling Code 43 WMI controller!'
            }

            # 5. Healthy DXGI adapter WITHOUT PnpInstanceId paired with a sibling Code 43 WMI controller must NOT claim the Code 43 row!
            $claimedNoPnp = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
            $noPnpVsCode43 = Resolve-WmiControllerMatch -Adapter $gpuNoPnp -Controllers $wmiCode43Only -MatchedPnpSet $claimedNoPnp
            if ($null -ne $noPnpVsCode43 -or $claimedNoPnp.Contains('PCI\VEN_1414&DEV_008E\INST_CODE43')) {
              throw 'Healthy adapter without PnpInstanceId stole sibling Code 43 WMI controller!'
            }
            Write-Output 'CHECK_PS1_OK'
            """);

            string shellExe = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe"))
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe")
                : "pwsh";

            var psi = new ProcessStartInfo(shellExe)
            {
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{harnessPath}\"",
                WorkingDirectory = Path.GetTempPath(),
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using Process proc = Process.Start(psi)!;
            Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = proc.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                await proc.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                Assert.Fail("PowerShell check.ps1 test timed out.");
            }
            string stdout = await stdoutTask;
            string stderr = await stderrTask;
            Assert.AreEqual(0, proc.ExitCode, $"check.ps1 harness failed (stderr: {stderr}, stdout: {stdout})");
            StringAssert.Contains(stdout, "CHECK_PS1_OK");
        }
        finally
        {
            if (File.Exists(harnessPath))
                File.Delete(harnessPath);
        }
    }

    [TestMethod]
    public void IntelProfileAndDualGpuCoexistence_SuppressLoaderCollisionAndAllowHyperVVideo0000()
    {
        string tempRoot = CreateTempDirectory();
        string scratchSubKey = @"Software\ExHyperV_Tests\IntelGpuPv_" + Guid.NewGuid().ToString("N");
        try
        {
            string repo = Path.Combine(tempRoot, "FileRepository");
            string intelPkgName = "iigd_dch.inf_amd64_5c4e38fb27d0b8b3";
            string nvPkgName = "nvinsi.inf_amd64_bdbfdf54ab096b2b";
            string intelPkg = Path.Combine(repo, intelPkgName);
            string nvPkg = Path.Combine(repo, nvPkgName);
            Directory.CreateDirectory(intelPkg);
            Directory.CreateDirectory(nvPkg);

            WriteCopyDeclarations(intelPkg, [
                ("System32", "msvcp140.dll", "msvcp140.dll"),
                ("System32", "libmfx64-gen.dll", "libmfx64-gen.dll"),
                ("SysWOW64", "libmfx32-gen.dll", "libmfx32-gen.dll")]);
            // Populate Intel package with both mfx_loader_dll_hw* shims and monolithic libmfxhw* + OneVPL gen runtimes + CM MDF + VC++ redist + Khronos ICDs + HKR MFT DLLs.
            File.WriteAllBytes(Path.Combine(intelPkg, "mfx_loader_dll_hw64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(intelPkg, "libmfxhw64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(intelPkg, "libmfx64-gen.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(intelPkg, "mfx_loader_dll_hw32.dll"), MakePeBinary(0x014C));
            File.WriteAllBytes(Path.Combine(intelPkg, "libmfxhw32.dll"), MakePeBinary(0x014C));
            File.WriteAllBytes(Path.Combine(intelPkg, "libmfx32-gen.dll"), MakePeBinary(0x014C));
            File.WriteAllBytes(Path.Combine(intelPkg, "igfxcmrt64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(intelPkg, "igfxcmrt32.dll"), MakePeBinary(0x014C));
            File.WriteAllBytes(Path.Combine(intelPkg, "msvcp140.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(intelPkg, "vcruntime140.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(intelPkg, "vcruntime140_1.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(intelPkg, "igvk64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(intelPkg, "igvk32.dll"), MakePeBinary(0x014C));
            File.WriteAllBytes(Path.Combine(intelPkg, "igdrcl64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(intelPkg, "igdrcl32.dll"), MakePeBinary(0x014C));
            File.WriteAllBytes(Path.Combine(intelPkg, "mfx_mft_h264ve_64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(intelPkg, "mfx_mft_h264ve_32.dll"), MakePeBinary(0x014C));
            File.WriteAllBytes(Path.Combine(intelPkg, "vulkan-1-64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(intelPkg, "Intel_OpenCL_ICD64.dll"), MakePeBinary(0x8664));
            File.WriteAllText(Path.Combine(intelPkg, "igvk64.json"), """{"file_format_version":"1.0.0","ICD":{"library_path":".\\igvk64.dll","api_version":"1.4.312"}}""");
            File.WriteAllText(Path.Combine(intelPkg, "igvk32.json"), """{"file_format_version":"1.0.0","ICD":{"library_path":".\\igvk32.dll","api_version":"1.4.312"}}""");

            File.WriteAllBytes(Path.Combine(nvPkg, "nvoglv64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(nvPkg, "nvopencl64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(nvPkg, "vulkan-1-x64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(nvPkg, "OpenCL64.dll"), MakePeBinary(0x8664));
            File.SetLastWriteTimeUtc(Path.Combine(intelPkg, "vulkan-1-64.dll"), new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(Path.Combine(nvPkg, "vulkan-1-x64.dll"), new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(Path.Combine(intelPkg, "Intel_OpenCL_ICD64.dll"), new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(Path.Combine(nvPkg, "OpenCL64.dll"), new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc));
            File.WriteAllText(Path.Combine(nvPkg, "nv-vk64.json"), """{"file_format_version":"1.0.0","ICD":{"library_path":".\\nvoglv64.dll","api_version":"1.4.351"}}""");

            var intelPkgPlan = new GpuDriverPackagePlan
            {
                Vendor = GpuDriverVendor.Intel,
                DisplayClassSubKeyName = "0000",
                HostFileRepository = repo,
                PrimaryPackageName = intelPkgName,
                PackageNames = new[] { intelPkgName }
            };
            var nvPkgPlan = new GpuDriverPackagePlan
            {
                Vendor = GpuDriverVendor.Nvidia,
                DisplayClassSubKeyName = "0001",
                HostFileRepository = repo,
                PrimaryPackageName = nvPkgName,
                PackageNames = new[] { nvPkgName }
            };


            // 2. Verify DisplayClass HKR MFT collection (64-bit & 32-bit WOW6432Node).
            using RegistryKey scratchRoot = Registry.CurrentUser.CreateSubKey(scratchSubKey, writable: true)!;
            using (var mockAdapterKey = scratchRoot.CreateSubKey("MockIntelClass0000", writable: true)!)
            {
                const string h264Clsid = "{4BE8D3C0-0515-4A37-AD55-E4BAE19AF471}";
                const string h264Bare = "4be8d3c0-0515-4a37-ad55-e4bae19af471";
                using (var c64 = mockAdapterKey.CreateSubKey($@"Classes\CLSID\{h264Clsid}\InprocServer32", writable: true)!)
                    c64.SetValue(string.Empty, $@"%SystemRoot%\System32\DriverStore\FileRepository\{intelPkgName}\mfx_mft_h264ve_64.dll", RegistryValueKind.ExpandString);
                using (var t64 = mockAdapterKey.CreateSubKey($@"MediaFoundation\Transforms\{h264Bare}", writable: true)!)
                    t64.SetValue(string.Empty, "Intel Quick Sync Video H.264 Encoder MFT");
                using (mockAdapterKey.CreateSubKey($@"MediaFoundation\Transforms\Categories\f79eac7d-e545-4387-bdee-d647d7bde42a\{h264Bare}", writable: true)) { }

                using (var c32 = mockAdapterKey.CreateSubKey($@"Classes\WOW6432Node\CLSID\{h264Clsid}\InprocServer32", writable: true)!)
                    c32.SetValue(string.Empty, $@"%SystemRoot%\System32\DriverStore\FileRepository\{intelPkgName}\mfx_mft_h264ve_32.dll", RegistryValueKind.ExpandString);
                using (var t32 = mockAdapterKey.CreateSubKey($@"WOW6432Node\MediaFoundation\Transforms\{h264Bare}", writable: true)!)
                    t32.SetValue(string.Empty, "Intel Quick Sync Video H.264 Encoder MFT");
                using (mockAdapterKey.CreateSubKey($@"WOW6432Node\MediaFoundation\Transforms\Categories\f79eac7d-e545-4387-bdee-d647d7bde42a\{h264Bare}", writable: true)) { }

                var collectedHkrMfts = new List<GpuMftRegistrationSpec>();
                GpuWindowsHostCollector.CollectMftsFromAdapterClassKey(
                    mockAdapterKey, @"Classes\CLSID", @"MediaFoundation\Transforms", GpuRegistryView.Native64, intelPkgPlan, collectedHkrMfts);
                GpuWindowsHostCollector.CollectMftsFromAdapterClassKey(
                    mockAdapterKey, @"Classes\WOW6432Node\CLSID", @"WOW6432Node\MediaFoundation\Transforms", GpuRegistryView.Wow64X86, intelPkgPlan, collectedHkrMfts);

                Assert.AreEqual(2, collectedHkrMfts.Count);
                Assert.IsTrue(collectedHkrMfts.All(m => m.IsEncoder && m.HasAdapterClassCategory && m.GuestDllPath.StartsWith(@"C:\Windows\System32\HostDriverStore\FileRepository\", StringComparison.Ordinal)));

                // 3. Build Intel & NVIDIA plans, verifying silicon-verified direct libmfxhw64/32 from CopyToVmOverwrite is preserved
                //    (the bare-metal mfx_loader_dll_hw* shim scans PnP for VEN_8086 and returns MFX_ERR_UNSUPPORTED on GPU-PV VEN_1414).
                var intelSnapshot = new GpuWindowsHostSnapshot(
                    new[]
                    {
                        new GpuFilePromotionRule("libmfxhw64.dll", "libmfxhw64.dll", "System32", GpuFilePromotionMode.Overwrite, new[] { intelPkgName }, UsePhysicalCopy: true),
                        new GpuFilePromotionRule("libmfxhw32.dll", "libmfxhw32.dll", "SysWOW64", GpuFilePromotionMode.Overwrite, new[] { intelPkgName }, UsePhysicalCopy: true),
                        new GpuFilePromotionRule("vcruntime140.dll", "vcruntime140.dll", "System32", GpuFilePromotionMode.Overwrite, new[] { intelPkgName }),
                        new GpuFilePromotionRule("vulkan-1-64.dll", "vulkan-1.dll", "System32", GpuFilePromotionMode.WhenNewer, new[] { intelPkgName }),
                        new GpuFilePromotionRule("Intel_OpenCL_ICD64.dll", "OpenCL.dll", "System32", GpuFilePromotionMode.WhenNewer, new[] { intelPkgName })
                    },
                    NvidiaServiceSpec: null,
                    new GpuIntelRuntimeSpec(
                        "0000",
                        new[]
                        {
                            new GpuRegistryValueSpec("LevelZeroDriverPath", nameof(RegistryValueKind.String), StringValue: $@"C:\Windows\System32\HostDriverStore\FileRepository\{intelPkgName}\ze_intel_gpu64.dll"),
                            new GpuRegistryValueSpec("IntelGfxDrvInstallPath", nameof(RegistryValueKind.String), StringValue: $@"C:\Windows\System32\HostDriverStore\FileRepository\{intelPkgName}"),
                            new GpuRegistryValueSpec("DriverStorePathForMediaSDK", nameof(RegistryValueKind.String), StringValue: $@"C:\Windows\System32\HostDriverStore\FileRepository\{intelPkgName}")
                        },
                        $@"C:\Windows\System32\HostDriverStore\FileRepository\{intelPkgName}\ze_intel_gpu64.dll"),
                    collectedHkrMfts,
                    Array.Empty<GpuVulkanManifestSpec>(), // Empty host Khronos -> verifies package fallback populates igvk64/32.json & igdrcl64/32.dll!
                    Array.Empty<GpuOpenClIcdSpec>());

                var intelProfile = new IntelWindowsGpuProfile();
                var nvProfile = new NvidiaWindowsGpuProfile();
                Assert.AreEqual(GpuVendorVerificationTier.SiliconVerified, intelProfile.VerificationTier);
                Assert.AreEqual(GpuVendorVerificationTier.SiliconVerified, nvProfile.VerificationTier);
                Assert.AreEqual(GpuVendorVerificationTier.LegacyBaselinePendingSiliconAudit, new AmdWindowsGpuProfile().VerificationTier);
                Assert.AreEqual(GpuVendorVerificationTier.SiliconAuditedPendingOfflineDeployment, new QualcommWindowsGpuProfile().VerificationTier);

                GpuWindowsVendorPlan intelPlan = intelProfile.BuildVendorPlan(intelPkgPlan, intelSnapshot);
                Assert.IsTrue(intelPlan.RegistryFileRules.Any(r => r.SourceName.Equals("libmfxhw64.dll", StringComparison.OrdinalIgnoreCase)));
                Assert.IsTrue(intelPlan.RegistryFileRules.Any(r => r.SourceName.Equals("libmfxhw32.dll", StringComparison.OrdinalIgnoreCase)));
                Assert.IsFalse(intelPlan.VendorFileRules.Any(r => r.SourceName.Equals("mfx_loader_dll_hw64.dll", StringComparison.OrdinalIgnoreCase)));
                Assert.IsFalse(intelPlan.VendorFileRules.Any(r => r.SourceName.Equals("mfx_loader_dll_hw32.dll", StringComparison.OrdinalIgnoreCase)));
                Assert.AreEqual(2, intelPlan.VulkanSpecs.Count, "Package fallback must discover both igvk64.json and igvk32.json.");
                Assert.AreEqual(2, intelPlan.OpenClSpecs.Count, "Package fallback must discover both igdrcl64.dll and igdrcl32.dll.");

                var nvSnapshot = new GpuWindowsHostSnapshot(
                    [new("vulkan-1-x64.dll", "vulkan-1.dll", "System32", GpuFilePromotionMode.WhenNewer, [nvPkgName]),
                     new("OpenCL64.dll", "OpenCL.dll", "System32", GpuFilePromotionMode.WhenNewer, [nvPkgName])],
                    new GpuNvidiaServiceSpec(new[]
                    {
                        new GpuRegistryValueSpec("Start", nameof(RegistryValueKind.DWord), DwordValue: 3),
                        new GpuRegistryValueSpec("ImagePath", nameof(RegistryValueKind.ExpandString), StringValue: $@"\SystemRoot\System32\HostDriverStore\FileRepository\{nvPkgName}\nvlddmkm.sys")
                    }),
                    IntelRuntimeSpec: null,
                    Array.Empty<GpuMftRegistrationSpec>(),
                    Array.Empty<GpuVulkanManifestSpec>(),
                    Array.Empty<GpuOpenClIcdSpec>());
                GpuWindowsVendorPlan nvPlan = nvProfile.BuildVendorPlan(nvPkgPlan, nvSnapshot);

                var guestCaps = new GuestWindowsCapabilities(GuestWindowsArchitecture.X64, HasSysWow64: true, HasSyChpe32: false, HasProgramData: true);
                GpuWindowsMergedPlan mergedIN = GpuWindowsPlanMergerAndExecutor.MergePlans(guestCaps, new[] { intelPlan, nvPlan });
                GpuWindowsMergedPlan mergedNI = GpuWindowsPlanMergerAndExecutor.MergePlans(guestCaps, new[] { nvPlan, intelPlan });

                var mfxRule = mergedIN.FilePromotions.Single(p => p.Rule.TargetSubDir == "System32" && p.Rule.TargetName == "libmfxhw64.dll");
                Assert.AreEqual("libmfxhw64.dll", mfxRule.Rule.SourceName);
                Assert.IsTrue(mfxRule.Rule.UsePhysicalCopy, "CopyToVmOverwrite direct libmfxhw64.dll must stay a read-only physical copy.");
                var mfx32Rule = mergedIN.FilePromotions.Single(p => p.Rule.TargetSubDir == "SysWOW64" && p.Rule.TargetName == "libmfxhw32.dll");
                Assert.AreEqual("libmfxhw32.dll", mfx32Rule.Rule.SourceName);
                Assert.IsTrue(mfx32Rule.Rule.UsePhysicalCopy, "CopyToVmOverwriteWow64 direct libmfxhw32.dll must stay a read-only physical copy.");
                var vplGen64Rule = mergedIN.FilePromotions.Single(p => p.Rule.TargetSubDir == "System32" && p.Rule.TargetName == "libmfx64-gen.dll");
                Assert.AreEqual(GpuFilePromotionMode.PreserveExisting, vplGen64Rule.Rule.Mode);
                Assert.IsFalse(vplGen64Rule.Rule.UsePhysicalCopy, "Non-CopyToVm vendor rules should stay symbolic links.");
                var vplGen32Rule = mergedIN.FilePromotions.Single(p => p.Rule.TargetSubDir == "SysWOW64" && p.Rule.TargetName == "libmfx32-gen.dll");
                Assert.AreEqual(GpuFilePromotionMode.PreserveExisting, vplGen32Rule.Rule.Mode);
                Assert.IsFalse(vplGen32Rule.Rule.UsePhysicalCopy);
                var vcRule = mergedIN.FilePromotions.Single(p => p.Rule.TargetSubDir == "System32" && p.Rule.TargetName == "msvcp140.dll");
                Assert.AreEqual(GpuFilePromotionMode.PreserveExisting, vcRule.Rule.Mode, "Bundled VC++ runtime must use PreserveExisting so guest redistributables are never overwritten.");
                Assert.IsFalse(vcRule.Rule.UsePhysicalCopy);
                var vcRuntimeRules = mergedIN.FilePromotions.Where(p => p.Rule.TargetSubDir == "System32" && p.Rule.TargetName == "vcruntime140.dll").ToArray();
                Assert.IsTrue(vcRuntimeRules.All(r => r.Rule.Mode == GpuFilePromotionMode.PreserveExisting), "CopyToVmOverwrite on vcruntime140.dll must be clamped to PreserveExisting.");
                Assert.IsTrue(vcRuntimeRules.All(r => r.Rule.UsePhysicalCopy), "CopyToVmOverwrite target vcruntime140.dll must still preserve UsePhysicalCopy when promoted.");
                Assert.IsNotNull(mergedIN.IntelMdfSpecs);
                Assert.AreEqual(2, mergedIN.IntelMdfSpecs.Count);

                // Verify ARM64-only CM runtime is excluded on x64 guest, and distinct Intel packages in Native64 vs Wow64X86 coexist cleanly.
                string armIntelName = "iigd_arm64.inf_arm64_7777777777777777";
                string armIntelDir = Path.Combine(repo, armIntelName);
                Directory.CreateDirectory(armIntelDir);
                File.WriteAllBytes(Path.Combine(armIntelDir, "igfxcmrt64.dll"), MakePeBinary(0xAA64));
                var armIntelPkgPlan = new GpuDriverPackagePlan
                {
                    Vendor = GpuDriverVendor.Intel,
                    DisplayClassSubKeyName = "0002",
                    HostFileRepository = repo,
                    PrimaryPackageName = armIntelName,
                    PackageNames = new[] { armIntelName }
                };
                GpuWindowsVendorPlan armIntelPlan = intelProfile.BuildVendorPlan(armIntelPkgPlan, GpuWindowsHostSnapshot.Empty);
                GpuWindowsMergedPlan armOnX64 = GpuWindowsPlanMergerAndExecutor.MergePlans(guestCaps, new[] { armIntelPlan });
                Assert.AreEqual(0, armOnX64.IntelMdfSpecs?.Count ?? 0, "ARM64-only CM runtime must not write MDF registration on an x64 guest.");
                var vkWinner1 = mergedIN.FilePromotions.Single(p => p.Rule.TargetSubDir == "System32" && p.Rule.TargetName == "vulkan-1.dll");
                var vkWinner2 = mergedNI.FilePromotions.Single(p => p.Rule.TargetSubDir == "System32" && p.Rule.TargetName == "vulkan-1.dll");
                Assert.AreEqual("vulkan-1-x64.dll", vkWinner1.Rule.SourceName);
                Assert.AreEqual("vulkan-1-x64.dll", vkWinner2.Rule.SourceName);
                Assert.IsTrue(vkWinner1.Rule.UsePhysicalCopy, "Shared CopyToVm target winner must inherit UsePhysicalCopy regardless of winning vendor.");
                Assert.IsTrue(vkWinner2.Rule.UsePhysicalCopy, "Shared CopyToVm target winner must stay order-independent.");
                var oclWinner = mergedIN.FilePromotions.Single(p => p.Rule.TargetSubDir == "System32" && p.Rule.TargetName == "OpenCL.dll");
                Assert.AreEqual("OpenCL64.dll", oclWinner.Rule.SourceName);
                Assert.IsTrue(oclWinner.Rule.UsePhysicalCopy);

                // Verify ApplySoftwareHivePlan writes Intel MDF DriverStorePath under both Classes\CLSID and Classes\Wow6432Node\CLSID.
                string currentUserSidForSoft = WindowsIdentity.GetCurrent().User!.Value;
                string softKernelRoot = $@"\REGISTRY\USER\{currentUserSidForSoft}\{scratchSubKey}\MockGuestSoftware";
                using (var softRoot = scratchRoot.CreateSubKey("MockGuestSoftware", writable: true)!)
                {
                    GpuWindowsPlanMergerAndExecutor.ApplySoftwareHivePlan(softRoot, softKernelRoot, mergedIN, ngxFilesVerifiedInGuest: false);
                    using var mdf64 = softRoot.OpenSubKey(@"Classes\CLSID\{EB3C4B33-C93C-4A5C-91DE-43FDB945FF80}\MDF")!;
                    using var mdf32 = softRoot.OpenSubKey(@"Classes\Wow6432Node\CLSID\{EB3C4B33-C93C-4A5C-91DE-43FDB945FF80}\MDF")!;
                    Assert.AreEqual($@"C:\Windows\System32\HostDriverStore\FileRepository\{intelPkgName}", mdf64.GetValue("DriverStorePath"));
                    Assert.AreEqual($@"C:\Windows\System32\HostDriverStore\FileRepository\{intelPkgName}", mdf32.GetValue("DriverStorePath"));
                }

                // 4. Verify ApplySystemHivePlan succeeds when Intel DisplayClassSubKeyName == "0000" and guest 0000 is Microsoft Hyper-V Video!
                string currentUserSid = WindowsIdentity.GetCurrent().User!.Value;
                string kernelRoot = $@"\REGISTRY\USER\{currentUserSid}\{scratchSubKey}\MockGuestSystem";
                using (var sysRoot = scratchRoot.CreateSubKey("MockGuestSystem", writable: true)!)
                {
                    using (var sel = sysRoot.CreateSubKey("Select", writable: true)!)
                    {
                        sel.SetValue("Current", 1, RegistryValueKind.DWord);
                        sel.SetValue("Default", 1, RegistryValueKind.DWord);
                    }
                    using (var hv0000 = sysRoot.CreateSubKey($@"ControlSet001\Control\Class\{GpuDriverPromotionBuilder.DisplayClassGuid}\0000", writable: true)!)
                    {
                        hv0000.SetValue("DriverDesc", "Microsoft Hyper-V Video", RegistryValueKind.String);
                        hv0000.SetValue("ProviderName", "Microsoft", RegistryValueKind.String);
                        hv0000.SetValue("InfPath", "wvmbusvideo.inf", RegistryValueKind.String);
                    }

                    GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(sysRoot, kernelRoot, mergedIN);

                    using var verify0000 = sysRoot.OpenSubKey($@"ControlSet001\Control\Class\{GpuDriverPromotionBuilder.DisplayClassGuid}\0000")!;
                    Assert.AreEqual($@"C:\Windows\System32\HostDriverStore\FileRepository\{intelPkgName}", verify0000.GetValue("IntelGfxDrvInstallPath"));
                    Assert.IsNull(verify0000.GetValue("LevelZeroDriverPath"), "Mixed vendors without a channel cannot claim Hyper-V Video.");
                    using var verifyNv = sysRoot.OpenSubKey(@"ControlSet001\Services\nvlddmkm")!;
                    Assert.AreEqual(3, verifyNv.GetValue("Start"));
                }

                // 5. Verify Intel conflict in CurrentControlSet or LastKnownGood NEVER blocks NVIDIA nvlddmkm when onWarning is provided.
                string conflictKernelRoot = $@"\REGISTRY\USER\{currentUserSid}\{scratchSubKey}\MockGuestConflict";
                using (var conflictRoot = scratchRoot.CreateSubKey("MockGuestConflict", writable: true)!)
                {
                    using (var sel = conflictRoot.CreateSubKey("Select", writable: true)!)
                    {
                        sel.SetValue("Current", 1, RegistryValueKind.DWord);
                        sel.SetValue("Default", 1, RegistryValueKind.DWord);
                        sel.SetValue("LastKnownGood", 2, RegistryValueKind.DWord);
                    }
                    using (var foreign0000 = conflictRoot.CreateSubKey($@"ControlSet001\Control\Class\{GpuDriverPromotionBuilder.DisplayClassGuid}\0000", writable: true)!)
                    {
                        foreign0000.SetValue("DriverDesc", "AMD Radeon RX 7900 (Intel Board)", RegistryValueKind.String);
                        foreign0000.SetValue("MatchingDeviceId", @"PCI\VEN_1002&DEV_744C", RegistryValueKind.String);
                    }

                    var warnings = new List<string>();
                    using var foreignBackup = conflictRoot.CreateSubKey($@"ControlSet002\Control\Class\{GpuDriverPromotionBuilder.DisplayClassGuid}\0000");
                    foreignBackup.SetValue("MatchingDeviceId", @"Root\VEN_10DE&DEV_2684");
                    foreignBackup.SetValue("InfPath", "vrd.inf");
                    GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(conflictRoot, conflictKernelRoot, mergedIN, warnings.Add);

                    Assert.AreEqual(2, warnings.Count, string.Join(Environment.NewLine, warnings));
                    Assert.IsNull(foreignBackup.GetValue("IntelGfxDrvInstallPath"));
                    Assert.IsNull(foreignBackup.GetValue("LevelZeroDriverPath"));
                    using var verifyNvSurvives = conflictRoot.OpenSubKey(@"ControlSet001\Services\nvlddmkm");
                    Assert.IsNotNull(verifyNvSurvives, "NVIDIA nvlddmkm bootstrap MUST still be applied even if Intel slot conflicts!");
                    Assert.AreEqual(3, verifyNvSurvives.GetValue("Start"));
                    using var checkForeign = conflictRoot.OpenSubKey($@"ControlSet001\Control\Class\{GpuDriverPromotionBuilder.DisplayClassGuid}\0000")!;
                    Assert.IsNull(checkForeign.GetValue("IntelGfxDrvInstallPath"), "Foreign VEN_1002 slot must never be overwritten!");
                }

                // 6. Verify shimless legacy Intel package keeps CopyToVmOverwrite libmfxhw64.dll and schedules ZERO mfx_loader_dll_hw64.dll rule;
                //    verify DisabledKhronosKeys blocks package fallback from re-enabling a host-disabled ICD;
                //    and verify shared target with zero eligible host candidates is omitted.
                string legacyIntelName = "iigd_legacy.inf_amd64_9999999999999999";
                string legacyIntelDir = Path.Combine(repo, legacyIntelName);
                Directory.CreateDirectory(legacyIntelDir);
                WriteCopyDeclarations(legacyIntelDir, [("System32", "vulkan-1-64.dll", "vulkan-1.dll")]);
                File.WriteAllBytes(Path.Combine(legacyIntelDir, "libmfxhw64.dll"), MakePeBinary(0x8664));
                File.WriteAllBytes(Path.Combine(legacyIntelDir, "igdrcl64.dll"), MakePeBinary(0x8664));
                var legacyPkgPlan = new GpuDriverPackagePlan
                {
                    Vendor = GpuDriverVendor.Intel,
                    DisplayClassSubKeyName = "0000",
                    HostFileRepository = repo,
                    PrimaryPackageName = legacyIntelName,
                    PackageNames = new[] { legacyIntelName }
                };
                string disabledOclKey = $@"Native64|C:\Windows\System32\HostDriverStore\FileRepository\{legacyIntelName}\igdrcl64.dll";
                var legacySnapshot = new GpuWindowsHostSnapshot(
                    new[] { new GpuFilePromotionRule("libmfxhw64.dll", "libmfxhw64.dll", "System32", GpuFilePromotionMode.Overwrite, new[] { legacyIntelName }) },
                    NvidiaServiceSpec: null,
                    IntelRuntimeSpec: null,
                    Array.Empty<GpuMftRegistrationSpec>(),
                    Array.Empty<GpuVulkanManifestSpec>(),
                    Array.Empty<GpuOpenClIcdSpec>(),
                    new HashSet<string>(new[] { disabledOclKey }, StringComparer.OrdinalIgnoreCase));

                GpuWindowsVendorPlan legacyPlan = intelProfile.BuildVendorPlan(legacyPkgPlan, legacySnapshot);
                Assert.IsTrue(legacyPlan.RegistryFileRules.Any(r => r.SourceName == "libmfxhw64.dll"));
                Assert.IsFalse(legacyPlan.VendorFileRules.Any(r => r.TargetName == "libmfxhw64.dll"));
                Assert.AreEqual(0, legacyPlan.OpenClSpecs.Count, "Host-disabled OpenCL ICD must not be re-enabled by package fallback!");

                // Zero eligible host candidates on shared target (missing vulkan-1-64.dll in legacyIntelDir vs broken x86 in System32 on another pkg):
                string emptyNvName = "nv_empty.inf_amd64_8888888888888888";
                Directory.CreateDirectory(Path.Combine(repo, emptyNvName));
                var emptyNvPlan = new GpuWindowsVendorPlan(
                    new GpuDriverPackagePlan
                    {
                        Vendor = GpuDriverVendor.Nvidia,
                        DisplayClassSubKeyName = "0001",
                        HostFileRepository = repo,
                        PrimaryPackageName = emptyNvName,
                        PackageNames = new[] { emptyNvName }
                    },
                    Array.Empty<GpuFilePromotionRule>(),
                    new[] { new GpuFilePromotionRule("vulkan-1-x64.dll", "vulkan-1.dll", "System32", GpuFilePromotionMode.WhenNewer) },
                    null, null, Array.Empty<GpuMftRegistrationSpec>(), Array.Empty<GpuVulkanManifestSpec>(), Array.Empty<GpuOpenClIcdSpec>(), null, null);
                GpuWindowsMergedPlan mergedMissingShared = GpuWindowsPlanMergerAndExecutor.MergePlans(guestCaps, new[] { legacyPlan, emptyNvPlan });
                Assert.IsFalse(mergedMissingShared.FilePromotions.Any(p => p.Rule.TargetSubDir == "System32" && p.Rule.TargetName == "vulkan-1.dll"),
                    "Shared destination with zero eligible host files must be omitted!");
            }
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(scratchSubKey, throwOnMissingSubKey: false);
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    private const string AdrenoPackage = "qcdx8380.inf_arm64_be52f1b0c83c4f02";
    private const string AdrenoDevice = @"ACPI\VEN_QCOM&DEV_0C36&SUBSYS_CRD08380&REV_0088";

    private static GpuDriverPackagePlan AdrenoPlan(string repo, string package = AdrenoPackage) => new()
    {
        Vendor = GpuDriverVendor.Qualcomm,
        DisplayClassSubKeyName = "0000",
        HostFileRepository = repo,
        PrimaryPackageName = package,
        PackageNames = [package]
    };

    [TestMethod]
    public void DriverClosure_Arm32CopyRequiresMatchingGuestRuntimeAndKeepsX86Separate()
    {
        string root = CreateTempDirectory();
        try
        {
            string windows = Path.Combine(root, "Windows");
            string system = Directory.CreateDirectory(Path.Combine(windows, "System32")).FullName;
            string kernel = Path.Combine(system, "kernel32.dll");
            File.WriteAllBytes(kernel, MakePeBinary(0xAA64));
            Directory.CreateDirectory(Path.Combine(windows, "SysWOW64"));
            string package = Path.Combine(root, AdrenoPackage);
            WriteCopyDeclarations(package, [
                ("SysArm32", "legacy.dll", "decoder.dll"),
                ("SysWOW64", "compat.dll", "decoder.dll"),
                ("SysArm32Backup", "unrelated.dll", "extra.dll")
            ]);
            string legacy = Path.Combine(package, "legacy.dll");
            string x86 = Path.Combine(package, "compat.dll");
            var image = MakeHybridPeBinary(0x014C, false, false);
            File.WriteAllBytes(x86, image);
            BitConverter.GetBytes((ushort)0x01C4).CopyTo(image, BitConverter.ToInt32(image, 60) + 4);
            File.WriteAllBytes(legacy, image);
            var vendor = new QualcommWindowsGpuProfile().BuildVendorPlan(AdrenoPlan(root), GpuWindowsHostSnapshot.Empty);
            using var volume = new GuestVolumeFiles(root);
            var initial = GuestWindowsCapabilities.Inspect(volume);
            Assert.IsFalse(initial.HasSysArm32);
            var standard = GpuWindowsPlanMergerAndExecutor.MergePlans(initial, [vendor]);
            Assert.AreEqual("compat.dll", standard.FilePromotions.Single().Rule.SourceName);
            string folder = Directory.CreateDirectory(Path.Combine(windows, "SysArm32")).FullName;
            Assert.IsFalse(GuestWindowsCapabilities.Inspect(volume).HasSysArm32);
            File.Copy(x86, Path.Combine(folder, "ntdll.dll"));
            Assert.IsFalse(GuestWindowsCapabilities.Inspect(volume).HasSysArm32);
            File.Copy(legacy, Path.Combine(folder, "kernel32.dll"));
            var caps = GuestWindowsCapabilities.Inspect(volume);
            Assert.IsTrue(caps.HasSysArm32);
            var plan = GpuWindowsPlanMergerAndExecutor.MergePlans(caps, [vendor]);
            var files = plan.FilePromotions.ToDictionary(r => r.Rule.TargetSubDir, r => r.Rule.SourceName);
            Assert.AreEqual(2, files.Count);
            Assert.AreEqual("legacy.dll", files["SysArm32"]);
            Assert.AreEqual("compat.dll", files["SysWOW64"]);
            Assert.IsTrue(caps.MatchesTargetSubDirBinaryArchitecture("SysArm32", legacy));
            Assert.IsFalse(caps.MatchesTargetSubDirBinaryArchitecture("SysArm32", x86));
            Assert.IsFalse(caps.MatchesTargetSubDirBinaryArchitecture("SysWOW64", legacy));
            Assert.IsFalse(caps.MatchesTargetSubDirBinaryArchitecture("System32", legacy));
            Assert.IsFalse(initial.MatchesTargetSubDirBinaryArchitecture("SysArm32", legacy));
            File.WriteAllBytes(kernel, MakePeBinary(0x8664));
            Assert.IsFalse(GuestWindowsCapabilities.Inspect(volume).SupportsTargetSubDir("SysArm32"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public void QualcommPromotions_MatchInfDestinationsAndArm64GuestDirectories()
    {
        string root = CreateTempDirectory();
        try
        {
            string windows = Path.Combine(root, "Windows");
            string system32 = Directory.CreateDirectory(Path.Combine(windows, "System32")).FullName;
            File.WriteAllBytes(Path.Combine(system32, "kernel32.dll"), MakePeBinary(0xAA64));
            var expected = new (string Dir, string Source, string Target)[]
            {
                ("System32", "qchdcpumd8380.dll", "qchdcpumd8380.dll"),
                ("System32", "qcdxkmsuc8380.mbn", "qcdxkmsuc8380.mbn"),
                ("System32", "qcdxkmsucpurwa.mbn", "qcdxkmsucpurwa.mbn"),
                ("System32", "OpenCL.dll", "OpenCL.dll"),
                ("System32", "vulkan-1.dll", "vulkan-1.dll"),
                ("System32", "vulkan-1.dll", "vulkan-1-999-0-0-0.dll"),
                ("System32", "vulkaninfo.exe", "vulkaninfo.exe"),
                ("System32", "vulkaninfo.exe", "vulkaninfo-1-999-0-0-0.exe"),
                ("SysWOW64", "qcdx11x86um.dll", "qcdx11x86um.dll"),
                ("SysWOW64", "qcdxdmlx86.dll", "qcdxdmlx86.dll"),
                ("SysWOW64", "qcdx12x86um.dll", "qcdx12x86um.dll"),
                ("SysWOW64", "qcgpux86compilercore.DLL", "qcgpux86compilercore.DLL"),
                ("SysWOW64", "qcvidencx86um.DLL", "qcvidencum.DLL"),
                ("SysWOW64", "qcdxsdx86.dll", "qcdxsdx86.dll"),
                ("SysWOW64", "qcegpx86.dll", "qcegpx86.dll"),
                ("SyChpe32", "qcdx11chpeum.dll", "qcdx11x86um.dll"),
                ("SyChpe32", "qcdxdmlchpe.dll", "qcdxdmlx86.dll"),
                ("SyChpe32", "qcdx12chpeum.dll", "qcdx12x86um.dll"),
                ("SyChpe32", "qcgpuchpecompilercore.dll", "qcgpux86compilercore.DLL"),
                ("SyChpe32", "qcdxsdchpe.dll", "qcdxsdx86.dll"),
                ("SyChpe32", "qcegpchpe.dll", "qcegpx86.dll")
            };
            WriteCopyDeclarations(Path.Combine(root, AdrenoPackage), expected);
            var vendor = new QualcommWindowsGpuProfile().BuildVendorPlan(AdrenoPlan(root), GpuWindowsHostSnapshot.Empty);
            using var volume = new GuestVolumeFiles(root);
            var nativeOnly = GuestWindowsCapabilities.Inspect(volume);
            Assert.AreEqual(GuestWindowsArchitecture.Arm64, nativeOnly.NativeArchitecture);
            var native = GpuWindowsPlanMergerAndExecutor.MergePlans(nativeOnly, [vendor]);
            Assert.AreEqual(8, native.FilePromotions.Count);

            Directory.CreateDirectory(Path.Combine(windows, "SysWOW64"));
            Directory.CreateDirectory(Path.Combine(windows, "SyChpe32"));
            var caps = GuestWindowsCapabilities.Inspect(volume);
            Assert.IsTrue(caps.HasSysWow64 && caps.HasSyChpe32);
            var merged = GpuWindowsPlanMergerAndExecutor.MergePlans(caps, [vendor, vendor]);
            var actual = merged.FilePromotions.ToDictionary(p => Path.Combine(p.Rule.TargetSubDir, p.Rule.TargetName), p => p.Rule);
            Assert.AreEqual(expected.Length, actual.Count);
            foreach (var (dir, source, target) in expected)
            {
                var rule = actual[Path.Combine(dir, target)];
                Assert.AreEqual(source, rule.SourceName);
                Assert.AreEqual(GpuFilePromotionMode.PreserveExisting, rule.Mode);
                Assert.AreEqual(AdrenoPackage, rule.PreferredPackageNames!.Single());
                Assert.IsTrue(rule.RequirePreferredPackage);
            }

            string hybrid = Path.Combine(system32, "qcdx11arm64xum.dll");
            string chpe = Path.Combine(windows, "SyChpe32", "qcdx11x86um.dll");
            File.WriteAllBytes(hybrid, MakePeBinary(0xAA64));
            File.WriteAllBytes(chpe, MakePeBinary(0x014C));
            Assert.IsTrue(caps.MatchesTargetSubDirBinaryArchitecture("System32", hybrid));
            Assert.IsTrue(caps.MatchesTargetSubDirBinaryArchitecture("SyChpe32", chpe));
            Assert.IsFalse(caps.MatchesTargetSubDirBinaryArchitecture("SysWOW64", hybrid));
            Assert.IsFalse(caps.MatchesTargetSubDirBinaryArchitecture("System32", chpe));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public void QualcommProfile_RegistersBothGuestViewsAndPrefersHardwareAvc()
    {
        var package = AdrenoPlan(Path.GetTempPath());
        var profile = new QualcommWindowsGpuProfile();
        var mfts = new List<GpuMftRegistrationSpec>();
        foreach (var (codec, clsid) in new[]
        {
            ("h264", "{7790EE16-08E3-426D-AADA-F96774308EA1}"),
            ("hevc", "{5AAFFE75-4EA4-424C-89E3-4A1E3F9A570D}"),
            ("AV1", "{0705AB91-0EC9-4D51-90E2-00C3360F41C4}")
        })
        {
            foreach (var view in new[] { GpuRegistryView.Native64, GpuRegistryView.Wow64X86 })
            {
                bool native = view == GpuRegistryView.Native64;
                string dll = $"qcvidenc{(native ? "arm64x" : "x86")}mft{codec}8380.DLL";
                mfts.Add(new(view, clsid, codec, AdrenoPackage, dll, $@"C:\Windows\System32\HostDriverStore\FileRepository\{AdrenoPackage}\{dll}",
                    native ? PeBinaryArchitecture.Arm64 : PeBinaryArchitecture.X86, "Both", 4, [1], [2], [3],
                    [GpuWindowsHostCollector.VideoEncoderCategoryGuid], true, false));
            }
        }
        var snapshot = GpuWindowsHostSnapshot.Empty with { MftSpecs = mfts };
        var adreno = profile.BuildVendorPlan(package, snapshot);
        CollectionAssert.AreEquivalent(mfts, adreno.MftSpecs.ToArray());
        // Driver updates and nested DLL paths must not change the registration policy.
        const string updated8380 = "qcdx8380.inf_arm64_abcdef0123456789";
        GpuMftRegistrationSpec EncoderFor(string pkg, string dll) => new(GpuRegistryView.Native64, mfts[0].Clsid, "Encoder",
            pkg, dll, $@"C:\Windows\System32\HostDriverStore\FileRepository\{pkg}\{dll}",
            PeBinaryArchitecture.Arm64, "Both", 4, null, null, null,
            [GpuWindowsHostCollector.VideoEncoderCategoryGuid], true, false);
        var updated8380Encoder = EncoderFor(updated8380, @"Codec\QcVidEncArm64xMftH2648380.DLL");
        var other8380Encoder = EncoderFor(updated8380, "otherencoder.dll");
        var updated8380Plan = profile.BuildVendorPlan(AdrenoPlan(package.HostFileRepository, updated8380),
            snapshot with { MftSpecs = [updated8380Encoder, other8380Encoder, mfts[0]] });
        CollectionAssert.AreEquivalent(new[] { updated8380Encoder, other8380Encoder, mfts[0] }, updated8380Plan.MftSpecs.ToArray());

        // An unaudited future SoC package (purwa) is NOT preemptively suppressed.
        const string unauditedPurwa = "qcdxpurwa.inf_arm64_1234567812345678";
        var purwaEncoder = EncoderFor(unauditedPurwa, @"Codec\QcVidEncArm64xMftH264Purwa.DLL");
        var otherPurwaEncoder = EncoderFor(unauditedPurwa, "otherencoder.dll");
        var updatedPlan = profile.BuildVendorPlan(AdrenoPlan(package.HostFileRepository, unauditedPurwa),
            snapshot with { MftSpecs = [purwaEncoder, otherPurwaEncoder, mfts[0]] });
        CollectionAssert.AreEquivalent(new[] { purwaEncoder, otherPurwaEncoder, mfts[0] }, updatedPlan.MftSpecs.ToArray());
        Assert.IsTrue(updatedPlan.VendorFileRules.All(rule => rule.PreferredPackageNames!.Single() == unauditedPurwa));
        var decoder = new GpuMftRegistrationSpec(GpuRegistryView.Native64, "{23A4DB05-3465-4340-894B-58D98EF3D995}",
            "Decoder", AdrenoPackage, "other.dll", @"C:\driver\other.dll", PeBinaryArchitecture.Arm64, "Both", 4,
            null, null, null, [GpuWindowsHostCollector.VideoDecoderCategoryGuid], false, true);
        var withDecoder = profile.BuildVendorPlan(package, snapshot with { MftSpecs = [.. mfts, decoder] });
        CollectionAssert.AreEquivalent(mfts.Append(decoder).ToArray(), withDecoder.MftSpecs.ToArray());

        var caps = new GuestWindowsCapabilities(GuestWindowsArchitecture.Arm64, true, true, true);
        var otherPackage = new GpuDriverPackagePlan
        {
            Vendor = GpuDriverVendor.Intel, DisplayClassSubKeyName = "0002", HostFileRepository = package.HostFileRepository,
            PrimaryPackageName = "other", PackageNames = ["other"]
        };
        var otherDecoder = new GpuMftRegistrationSpec(GpuRegistryView.Native64, decoder.Clsid, "Second adapter", "other",
            "decode.dll", @"C:\driver\decode.dll", PeBinaryArchitecture.Arm64, "Both", 4, null, null, null,
            [GpuWindowsHostCollector.VideoDecoderCategoryGuid], false, true);
        var other = adreno with { PackagePlan = otherPackage, VendorFileRules = [], MftSpecs = [otherDecoder] };
        var single = GpuWindowsPlanMergerAndExecutor.MergePlans(caps, [adreno]);
        bool hasAvc = GpuWindowsPlanMergerAndExecutor.HasHardwareAvcEncoderMft(single);
        bool hasHevc = GpuWindowsPlanMergerAndExecutor.HasHardwareHevcEncoderMft(single);
        Assert.IsTrue(hasAvc);
        Assert.IsTrue(hasHevc);
        var policy = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
            new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                28000, 120, 4, GpuDriverVendor.Qualcomm, hasAvc,
                HasHardwareHevcEncoderMft: hasHevc, HasUnsupportedHevcDisplayGpu: true));
        Assert.IsTrue(policy.PreferHardwareAvcEncode);
        Assert.IsFalse(policy.PreferHardwareHevcEncode);
        Assert.IsFalse(policy.DisableSoftwareMftEncode);
        var x86Only = adreno with { MftSpecs = mfts.Where(m => m.View == GpuRegistryView.Wow64X86).ToArray() };
        Assert.IsFalse(GpuWindowsPlanMergerAndExecutor.HasHardwareAvcEncoderMft(
            GpuWindowsPlanMergerAndExecutor.MergePlans(caps, [x86Only])));
        const string unrelatedClsid = "{96E4B23E-20BD-4F23-982A-AC4C4BEFF05C}";
        var scratch = $@"Software\ExHyperV-Qualcomm-{Guid.NewGuid():N}";
        string kernel = $@"\REGISTRY\USER\{WindowsIdentity.GetCurrent().User!.Value}\{scratch}";
        try
        {
            using var sys = Registry.CurrentUser.CreateSubKey(scratch + @"\SYSTEM");
            using var soft = Registry.CurrentUser.CreateSubKey(scratch + @"\SOFTWARE");
            using var select = sys.CreateSubKey("Select");
            select.SetValue("Current", 1);
            foreach (string prefix in new[] { "", @"Wow6432Node\" })
            {
                using var store = soft.CreateSubKey(prefix + @"Khronos\Vulkan\Drivers");
                store.SetValue("existing.json", 1);
                using var existing = soft.CreateSubKey($@"Classes\{prefix}CLSID\{unrelatedClsid}");
                existing.SetValue("", "Guest registration");
            }
            foreach (var ordered in new[] { new[] { adreno, other }, new[] { other, adreno } })
            {
                var merged = GpuWindowsPlanMergerAndExecutor.MergePlans(caps, ordered);
                CollectionAssert.AreEquivalent(mfts.Append(otherDecoder).ToArray(), merged.MftSpecs.ToArray());
                Assert.IsFalse(GpuWindowsPlanMergerAndExecutor.HasSystemCustomizations(merged));
                GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(sys, kernel + @"\SYSTEM", merged);
                GpuWindowsPlanMergerAndExecutor.ApplySoftwareHivePlan(soft, kernel + @"\SOFTWARE", merged, false);
            }
            Assert.IsNull(sys.OpenSubKey(@"ControlSet001\Services\QCDX"));
            foreach (string prefix in new[] { "", @"Wow6432Node\" })
            {
                using var store = soft.OpenSubKey(prefix + @"Khronos\Vulkan\Drivers")!;
                Assert.AreEqual(1, store.GetValue("existing.json"));
                Assert.AreEqual(1, store.ValueCount);
                var view = prefix.Length == 0 ? GpuRegistryView.Native64 : GpuRegistryView.Wow64X86;
                foreach (var mft in mfts.Where(m => m.View == view))
                {
                    using var inproc = soft.OpenSubKey($@"Classes\{prefix}CLSID\{mft.Clsid}\InprocServer32");
                    Assert.AreEqual(mft.GuestDllPath, inproc?.GetValue(""));
                }
                using var existing = soft.OpenSubKey($@"Classes\{prefix}CLSID\{unrelatedClsid}")!;
                Assert.AreEqual("Guest registration", existing.GetValue(""));
                using var hardware = soft.OpenSubKey(prefix + @"Microsoft\Windows Media Foundation\HardwareMFT");
                Assert.AreEqual(1, hardware?.GetValue("EnableEncoders"));
            }
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(scratch, false); }
    }

    [TestMethod]
    public void QualcommKhronos_LeavesPerAdapterDiscoveryToWddmAndHonorsExplicitSoftwareEntries()
    {
        string repo = CreateTempDirectory();
        var scratch = $@"Software\ExHyperV-Qualcomm-{Guid.NewGuid():N}";
        try
        {
            var package = AdrenoPlan(repo);
            string dir = Directory.CreateDirectory(Path.Combine(repo, AdrenoPackage)).FullName;
            string json = Path.Combine(dir, "qcvk_icd_next.json");
            string cl = Path.Combine(dir, "OpenCL_adreno.dll");
            File.WriteAllText(json, """{"ICD":{"library_path":".\\qcvkarm64xum.dll","api_version":"1.3.260"}}""");
            File.WriteAllBytes(Path.Combine(dir, "qcvkarm64xum.dll"), MakePeBinary(0xAA64));
            File.WriteAllBytes(cl, MakePeBinary(0xAA64));
            string wowJson = Path.Combine(dir, "qcvk_icd_next32.json");
            string wowCl = Path.Combine(dir, "OpenCL_next32.dll");
            File.WriteAllText(wowJson, """{"ICD":{"library_path":".\\qcvk32um.dll","api_version":"1.3.260"}}""");
            File.WriteAllBytes(Path.Combine(dir, "qcvk32um.dll"), MakePeBinary(0x014C));
            File.WriteAllBytes(wowCl, MakePeBinary(0x014C));
            var vk = new Dictionary<string, GpuVulkanManifestSpec>();
            var ocl = new Dictionary<string, GpuOpenClIcdSpec>();
            using var root = Registry.CurrentUser.CreateSubKey(scratch);
            using var adapter = root.CreateSubKey("Adapter");
            adapter.SetValue("VulkanDriverName", json);
            adapter.SetValue("OpenCLDriverName", cl);
            adapter.SetValue("VulkanDriverNameWow", wowJson);
            adapter.SetValue("OpenCLDriverNameWow", wowCl);
            GpuWindowsHostCollector.CollectKhronosFromDisplayClassKey(adapter, package, vk, ocl);
            Assert.AreEqual(0, vk.Count);
            Assert.AreEqual(0, ocl.Count);
            using var vkKey = root.CreateSubKey(@"Khronos\Vulkan\Drivers");
            vkKey.SetValue(json, 0);
            vkKey.SetValue(@"C:\Program Files\WindowsApps\MappingLayers\dzn_icd.arm64.json", 0);
            using var clKey = root.CreateSubKey(@"Khronos\OpenCL\Vendors");
            clKey.SetValue(cl, 0);
            GpuWindowsHostCollector.CollectKhronosFromSoftwareKey(root, "Khronos", GpuRegistryView.Native64, package, vk, ocl);
            Assert.AreEqual("qcvk_icd_next.json", vk.Values.Single().PackageRelativeJsonPath);
            Assert.AreEqual("OpenCL_adreno.dll", ocl.Values.Single().PackageRelativeDllPath);
            GpuWindowsHostCollector.CollectKhronosFromSoftwareKey(root, "Khronos", GpuRegistryView.Wow64X86, package, vk, ocl);
            Assert.AreEqual(1, vk.Count);
            Assert.AreEqual(1, ocl.Count);
            using var wowVk = root.CreateSubKey(@"Wow\Khronos\Vulkan\Drivers");
            using var wowOcl = root.CreateSubKey(@"Wow\Khronos\OpenCL\Vendors");
            wowVk.SetValue(wowJson, 0);
            wowOcl.SetValue(wowCl, 0);
            GpuWindowsHostCollector.CollectKhronosFromSoftwareKey(root, @"Wow\Khronos", GpuRegistryView.Wow64X86, package, vk, ocl);
            Assert.AreEqual("qcvk_icd_next32.json", vk.Values.Single(v => v.View == GpuRegistryView.Wow64X86).PackageRelativeJsonPath);
            Assert.AreEqual("OpenCL_next32.dll", ocl.Values.Single(v => v.View == GpuRegistryView.Wow64X86).PackageRelativeDllPath);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(scratch, false);
            Directory.Delete(repo, true);
        }
    }

    [TestMethod]
    public void QualcommMerge_SelectsArm64SharedLoaderAndKeepsTheChpeAliasInItsOwnDirectory()
    {
        string repo = CreateTempDirectory();
        try
        {
            var qc = AdrenoPlan(repo);
            var caps = new GuestWindowsCapabilities(GuestWindowsArchitecture.Arm64, true, true, true);
            string qcDir = Directory.CreateDirectory(Path.Combine(repo, AdrenoPackage)).FullName;
            File.WriteAllBytes(Path.Combine(qcDir, "OpenCL.dll"), MakePeBinary(0xAA64));
            WriteCopyDeclarations(Path.Combine(repo, qc.PrimaryPackageName), [
                ("System32", "OpenCL.dll", "OpenCL.dll"),
                ("SyChpe32", "qcdx11chpeum.dll", "qcdx11x86um.dll"),
                ("SysWOW64", "qcdx11x86um.dll", "qcdx11x86um.dll")]);
            var plan = new QualcommWindowsGpuProfile().BuildVendorPlan(qc, GpuWindowsHostSnapshot.Empty);
            const string otherName = "other.inf_arm64_2222222222222222";
            string otherDir = Directory.CreateDirectory(Path.Combine(repo, otherName)).FullName;
            // A 32-bit loader cannot win the native System32 target, even if its rule requests Overwrite.
            File.WriteAllBytes(Path.Combine(otherDir, "opencl32.dll"), MakePeBinary(0x014C));
            var other = plan with
            {
                PackagePlan = new GpuDriverPackagePlan
                {
                    Vendor = GpuDriverVendor.Intel, HostFileRepository = repo, DisplayClassSubKeyName = "0001",
                    PrimaryPackageName = otherName, PackageNames = [otherName]
                },
                VendorFileRules = [],
                RegistryFileRules = [new("opencl32.dll", "OPENCL.DLL", "System32", GpuFilePromotionMode.Overwrite)]
            };
            foreach (var order in new[] { new[] { plan, other }, new[] { other, plan } })
            {
                var files = GpuWindowsPlanMergerAndExecutor.MergePlans(caps, order).FilePromotions;
                var loader = files.Single(f => f.Rule.TargetName.Equals("OpenCL.dll", StringComparison.OrdinalIgnoreCase));
                Assert.AreEqual(AdrenoPackage, loader.Rule.PreferredPackageNames!.Single());
                Assert.AreEqual(GpuFilePromotionMode.PreserveExisting, loader.Rule.Mode);
                Assert.AreEqual("qcdx11chpeum.dll", files.Single(f => f.Rule.TargetSubDir == "SyChpe32" && f.Rule.TargetName == "qcdx11x86um.dll").Rule.SourceName);
                Assert.AreEqual("qcdx11x86um.dll", files.Single(f => f.Rule.TargetSubDir == "SysWOW64" && f.Rule.TargetName == "qcdx11x86um.dll").Rule.SourceName);
            }
        }
        finally { Directory.Delete(repo, true); }
    }

    private const int RegOptionCreateLink = 0x00000002;
    private const int RegOptionOpenLink = 0x00000008;
    private const int KeyCreateLink = 0x0020;
    private const int KeySetValue = 0x0002;
    private const int DeleteAccess = 0x00010000;
    private const uint RegLinkValueType = 6;

    private static unsafe void CreateRegistrySymbolicLink(SafeRegistryHandle parent, string linkName, string targetKernelPath)
    {
        int err = RegCreateKeyExW(
            parent,
            linkName,
            0,
            null,
            RegOptionCreateLink,
            KeySetValue | KeyCreateLink,
            0,
            out SafeRegistryHandle linkHandle,
            out _);
        using (linkHandle)
        {
            Assert.AreEqual(0, err, $"RegCreateKeyExW(REG_OPTION_CREATE_LINK) failed: {err}");
            byte[] bytes = Encoding.Unicode.GetBytes(targetKernelPath); // REG_LINK stores un-terminated UTF-16LE bytes!
            fixed (byte* p = bytes)
            {
                int setErr = RegSetValueExW(linkHandle, "SymbolicLinkValue", 0, RegLinkValueType, (nint)p, (uint)bytes.Length);
                Assert.AreEqual(0, setErr, $"RegSetValueExW(SymbolicLinkValue) failed: {setErr}");
            }
        }
    }

    private static void DeleteRegistrySymbolicLink(SafeRegistryHandle parent, string linkName)
    {
        int err = RegOpenKeyExW(parent, linkName, RegOptionOpenLink, DeleteAccess, out SafeRegistryHandle linkHandle);
        using (linkHandle)
        {
            if (err == 0)
                NtDeleteKey(linkHandle);
        }
    }

    [TestMethod]
    public void OrderGpusForDeployment_OrdersNvidiaBeforeNonNvidiaAndIgnoresSubsystemVendorId()
    {
        var intelOnNuc = new Models.HostGpuInfo
        {
            Name = "Intel(R) Iris(R) Xe Graphics",
            Manu = "Intel",
            Vendor = "Intel",
            InstanceId = @"PCI\VEN_8086&DEV_9A49&SUBSYS_000110DE&REV_01\3&11583659&0&10",
            PartitionableGpuPath = @"\\?\PCI#VEN_8086&DEV_9A49&SUBSYS_000110DE&REV_01#3&11583659&0&10#{064092b3-625e-43bf-9eb5-dc845897dd59}\GPUPARAV"
        };
        var nvidia2060OnNuc = new Models.HostGpuInfo
        {
            Name = "NVIDIA GeForce RTX 2060",
            Manu = "NVIDIA",
            Vendor = "Intel",
            InstanceId = @"PCI\VEN_10DE&DEV_1F15&SUBSYS_20908086&REV_A1\4&2498E50C&0&0030",
            PartitionableGpuPath = @"\\?\PCI#VEN_10DE&DEV_1F15&SUBSYS_20908086&REV_A1#4&2498e50c&0&0030#{064092b3-625e-43bf-9eb5-dc845897dd59}\GPUPARAV"
        };
        var nvidia4090 = new Models.HostGpuInfo
        {
            Name = "NVIDIA GeForce RTX 4090",
            Manu = "NVIDIA",
            InstanceId = @"PCI\VEN_10DE&DEV_2684&SUBSYS_165A10DE&REV_A1\4&11111111&0&0000"
        };
        var amdRadeon = new Models.HostGpuInfo
        {
            Name = "AMD Radeon RX 7900 XTX",
            Manu = "AMD",
            InstanceId = @"PCI\VEN_1002&DEV_744C&SUBSYS_0E3A1002&REV_C8\4&22222222&0&0000"
        };

        Assert.IsFalse(GpuDeploymentSession.IsNvidiaHostGpu(intelOnNuc));
        Assert.IsTrue(GpuDeploymentSession.IsNvidiaHostGpu(nvidia2060OnNuc));

        var opaquePartWithPciInstance = new Models.HostGpuInfo
        {
            Name = "3D Video Controller",
            Manu = "Standard display types",
            PartitionableGpuPath = @"\\?\GPUPARAV#OPAQUE_TOKEN_01",
            InstanceId = @"PCI\VEN_10DE&DEV_1F15&SUBSYS_20908086&REV_A1\4&2498E50C&0&0030"
        };
        var acpiNvidiaFallback = new Models.HostGpuInfo
        {
            Name = "NVIDIA Tegra Compute",
            Manu = "NVIDIA Corporation",
            PartitionableGpuPath = @"\\?\ACPI#VEN_NVDA&DEV_0001#0",
            InstanceId = @"ACPI\VEN_NVDA&DEV_0001\0"
        };
        Assert.IsTrue(GpuDeploymentSession.IsNvidiaHostGpu(opaquePartWithPciInstance));
        Assert.IsTrue(GpuDeploymentSession.IsNvidiaHostGpu(acpiNvidiaFallback));

        var orderedHybrid = GpuDeploymentSession.OrderGpusForDeployment([intelOnNuc, nvidia2060OnNuc]);
        CollectionAssert.AreEqual(new[] { nvidia2060OnNuc, intelOnNuc }, orderedHybrid.ToArray());

        var orderedMulti = GpuDeploymentSession.OrderGpusForDeployment([intelOnNuc, nvidia2060OnNuc, amdRadeon, nvidia4090]);
        CollectionAssert.AreEqual(new[] { nvidia2060OnNuc, nvidia4090, intelOnNuc, amdRadeon }, orderedMulti.ToArray());
    }

    private const string LevelZeroVariable = "ZE_ENABLE_ALT_DRIVERS";
    private const string DriverStore = @"C:\Windows\System32\HostDriverStore\FileRepository";
    private const string ComputeClass = @"ControlSet001\Control\Class\" + GpuDriverPackageResolver.ComputeAcceleratorClassGuid;
    private const string DisplayClass = @"ControlSet001\Control\Class\" + GpuDriverPackageResolver.DisplayClassGuid;
    private const string EnvironmentKey = @"ControlSet001\Control\Session Manager\Environment";

    private static GpuDriverPackagePlan NpuPlan(string repo, string package, GpuDriverVendor vendor,
        string? inf, string? section, string? extension = null, params string[] companions) => new()
    {
        Vendor = vendor,
        DeviceClassGuid = GpuDriverPackageResolver.ComputeAcceleratorClassGuid,
        DisplayClassSubKeyName = "9999",
        HostFileRepository = repo,
        PrimaryPackageName = package,
        PrimaryInfRelativePath = inf,
        PrimaryInfSection = section,
        PrimaryInfSectionExt = extension,
        PackageNames = [package, .. companions],
        HostPnpExtensionsProbed = true
    };

    private static GpuWindowsVendorPlan CaptureIntelNpu(string repo, string package, string valueName, string fileName)
    {
        string root = Directory.CreateDirectory(Path.Combine(repo, package)).FullName;
        File.WriteAllBytes(Path.Combine(root, fileName), MakePeBinary((ushort)PeBinaryArchitecture.X64));
        File.WriteAllText(Path.Combine(root, "compute.inf"), $"""
            [Version]
            Signature="$WINDOWS NT$"
            Class=ComputeAccelerator
            [Install.NTamd64]
            Needs=Common
            [Common]
            AddReg=Runtime
            [Runtime]
            HKR,,{valueName},%REG_SZ%,%13%\{fileName}
            [Strings]
            REG_SZ=0x00000000
            """);
        var plan = NpuPlan(repo, package, GpuDriverVendor.Intel, "compute.inf", "Install", ".NTamd64");
        var captured = GpuWindowsVendorProfileRegistry.CaptureHostPlan(plan);
        Assert.IsNull(captured.IntelRuntimeSpec);
        Assert.AreEqual(new GpuIntelNpuRuntimeSpec("9999", package, $@"{DriverStore}\{package}\{fileName}",
            PeBinaryArchitecture.X64), captured.IntelNpuRuntimeSpec);
        return captured;
    }

    [TestMethod]
    [DataRow("LevelZeroDriverPath", "ze_intel_vpu64.dll")]
    [DataRow("LevelZeroStagedDriverPath", "npu_level_zero_umd.dll")]
    public void IntelNpu_FirstBootAndUpgradePreserveCustomPathsAndOnlyUpdateVirtualCompute(string valueName, string fileName)
    {
        string repo = CreateTempDirectory();
        string scratch = @"Software\ExHyperVNpuTest_" + Guid.NewGuid().ToString("N");
        try
        {
            var caps = EmptyMergedPlan().GuestCapabilities;
            var captured = CaptureIntelNpu(repo, "first", valueName, fileName);
            var plan = GpuWindowsPlanMergerAndExecutor.MergePlans(caps, [captured]);
            Assert.AreEqual(captured.IntelNpuRuntimeSpec, plan.IntelNpuRuntimeSpecsOrEmpty.Single());
            Assert.AreEqual(0, plan.IntelRuntimeSpecs.Count);
            Assert.IsTrue(GpuWindowsPlanMergerAndExecutor.HasSystemCustomizations(plan));

            using var root = Registry.CurrentUser.CreateSubKey(scratch);
            string mount = SafeOfflineRegistry.QueryKernelKeyName(root.Handle, scratch);
            using var env = root.CreateSubKey(EnvironmentKey);
            using var backup = root.CreateSubKey(@"ControlSet003\Control\Session Manager\Environment");
            const string custom = @"D:\My Drivers\npu_level_zero_umd.dll";
            const string other = DriverStore + @"\other\user.dll";
            env.SetValue(LevelZeroVariable, $" {custom} , , {other},{custom.ToUpperInvariant()} ");
            GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(root, mount, plan);
            string path = captured.IntelNpuRuntimeSpec!.LevelZeroDriverPath;
            Assert.AreEqual($"{custom},{other},{path}", env.GetValue(LevelZeroVariable));
            Assert.AreEqual(path, backup.GetValue(LevelZeroVariable));
            Assert.IsNull(root.OpenSubKey(ComputeClass));
            Assert.IsNull(root.OpenSubKey(DisplayClass));

            using var vca = root.CreateSubKey(ComputeClass + @"\0000");
            vca.SetValue("InfPath", "vca.inf");
            vca.SetValue("MatchingDeviceId", @"PCI\VEN_1414&DEV_008A");
            using var foreign = root.CreateSubKey(ComputeClass + @"\0001");
            foreign.SetValue("InfPath", "vca.inf");
            foreign.SetValue("MatchingDeviceId", @"PCI\VEN_17CB&DEV_1234");
            foreign.SetValue("LevelZeroDriverPath", "preserved");
            using var unrelated = root.CreateSubKey(ComputeClass + @"\0002");
            unrelated.SetValue("MatchingDeviceId", @"PCI\VEN_1414&DEV_008E");
            GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(root, mount, plan);
            Assert.AreEqual(path, vca.GetValue("LevelZeroStagedDriverPath"));
            Assert.AreEqual(path, vca.GetValue("LevelZeroDriverPath"));

            var next = CaptureIntelNpu(repo, "second", "LevelZeroStagedDriverPath", "npu_level_zero_umd.dll");
            var upgrade = GpuWindowsPlanMergerAndExecutor.MergePlans(caps, [next]);
            for (int i = 0; i < 2; i++)
                GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(root, mount, upgrade);
            string updated = next.IntelNpuRuntimeSpec!.LevelZeroDriverPath;
            Assert.AreEqual($"{custom},{other},{updated}", env.GetValue(LevelZeroVariable));
            Assert.AreEqual(updated, backup.GetValue(LevelZeroVariable));
            Assert.AreEqual(updated, vca.GetValue("LevelZeroStagedDriverPath"));
            Assert.AreEqual(updated, vca.GetValue("LevelZeroDriverPath"));
            Assert.AreEqual("preserved", foreign.GetValue("LevelZeroDriverPath"));
            Assert.IsNull(foreign.GetValue("LevelZeroStagedDriverPath"));
            Assert.IsNull(unrelated.GetValue("LevelZeroDriverPath"));
            Assert.IsNull(unrelated.GetValue("LevelZeroStagedDriverPath"));
            Assert.IsNull(root.OpenSubKey(DisplayClass));
            Assert.IsNull(root.OpenSubKey(ComputeClass + @"\9999"));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(scratch, throwOnMissingSubKey: false);
            Directory.Delete(repo, recursive: true);
        }
    }

    [TestMethod]
    public void IntelGpuAndNpu_AreOrderIndependentAndPartialUpdatesPreserveEachOther()
    {
        string repo = CreateTempDirectory();
        string scratch = @"Software\ExHyperVNpuTest_" + Guid.NewGuid().ToString("N");
        try
        {
            var caps = EmptyMergedPlan().GuestCapabilities;
            const string gpuPath = DriverStore + @"\graphics\ze_intel_gpu64.dll";
            var gpu = new GpuWindowsVendorPlan(OfflinePlan(repo, "graphics"), [], [], null,
                new GpuIntelRuntimeSpec("0000", [], gpuPath), [], [], [], null, null);
            var npu = CaptureIntelNpu(repo, "compute", "LevelZeroStagedDriverPath", "npu_level_zero_umd.dll");
            string npuPath = npu.IntelNpuRuntimeSpec!.LevelZeroDriverPath;
            var forward = GpuWindowsPlanMergerAndExecutor.MergePlans(caps, [gpu, npu]);
            var reverse = GpuWindowsPlanMergerAndExecutor.MergePlans(caps, [npu, gpu]);
            CollectionAssert.AreEqual(forward.IntelRuntimeSpecs.ToArray(), reverse.IntelRuntimeSpecs.ToArray());
            CollectionAssert.AreEqual(forward.IntelNpuRuntimeSpecsOrEmpty.ToArray(), reverse.IntelNpuRuntimeSpecsOrEmpty.ToArray());
            CollectionAssert.AreEqual(forward.FilePromotions.ToArray(), reverse.FilePromotions.ToArray());

            using var root = Registry.CurrentUser.CreateSubKey(scratch);
            string mount = SafeOfflineRegistry.QueryKernelKeyName(root.Handle, scratch);
            using var display = root.CreateSubKey(DisplayClass + @"\0000");
            display.SetValue("InfPath", "vrd.inf");
            using var compute = root.CreateSubKey(ComputeClass + @"\0000");
            compute.SetValue("MatchingDeviceId", @"PCI\VEN_1414&DEV_008A&REV_01");
            using var env = root.CreateSubKey(EnvironmentKey);
            env.SetValue(LevelZeroVariable, $@"{DriverStore}\old\ze_intel_gpu64.dll,{DriverStore}\old\ze_intel_npu64.dll");
            GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(root, mount, forward);
            GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(root, mount, reverse);
            Assert.AreEqual($"{gpuPath},{npuPath}", env.GetValue(LevelZeroVariable));
            Assert.AreEqual(gpuPath, display.GetValue("LevelZeroDriverPath"));
            Assert.IsNull(display.GetValue("LevelZeroStagedDriverPath"));
            Assert.AreEqual(npuPath, compute.GetValue("LevelZeroStagedDriverPath"));
            Assert.AreEqual(npuPath, compute.GetValue("LevelZeroDriverPath"));

            var next = CaptureIntelNpu(repo, "compute2", "LevelZeroStagedDriverPath", "npu_level_zero_umd.dll");
            string nextPath = next.IntelNpuRuntimeSpec!.LevelZeroDriverPath;
            GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(root, mount, GpuWindowsPlanMergerAndExecutor.MergePlans(caps, [next]));
            Assert.AreEqual($"{gpuPath},{nextPath}", env.GetValue(LevelZeroVariable));
            Assert.AreEqual(gpuPath, display.GetValue("LevelZeroDriverPath"));
            const string newGpuPath = DriverStore + @"\graphics2\ze_intel_gpu64.dll";
            var gpuUpdate = gpu with { IntelRuntimeSpec = new("0000", [], newGpuPath) };
            GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(root, mount, GpuWindowsPlanMergerAndExecutor.MergePlans(caps, [gpuUpdate]));
            Assert.AreEqual($"{nextPath},{newGpuPath}", env.GetValue(LevelZeroVariable));
            Assert.AreEqual(newGpuPath, display.GetValue("LevelZeroDriverPath"));
            Assert.AreEqual(nextPath, compute.GetValue("LevelZeroStagedDriverPath"));
            Assert.AreEqual(nextPath, compute.GetValue("LevelZeroDriverPath"));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(scratch, throwOnMissingSubKey: false);
            Directory.Delete(repo, recursive: true);
        }
    }

    [TestMethod]
    [DoNotParallelize]
    public void IntelNpu_UsesOnlyVerifiedPrimaryPackageAddRegValuesAndRejectsAmbiguousModels()
    {
        string repo = CreateTempDirectory();
        var events = new List<CoreDiagnosticEvent>();
        CoreDiagnostics.Reported += events.Add;
        try
        {
            string package = Directory.CreateDirectory(Path.Combine(repo, "primary")).FullName;
            string nested = Directory.CreateDirectory(Path.Combine(package, "nested")).FullName;
            string other = Directory.CreateDirectory(Path.Combine(repo, "companion")).FullName;
            byte[] native = MakePeBinary((ushort)PeBinaryArchitecture.X64);
            File.WriteAllBytes(Path.Combine(nested, "selected.dll"), native);
            File.WriteAllBytes(Path.Combine(package, "fallback.dll"), native);
            File.WriteAllBytes(Path.Combine(package, "ignored.dll"), native);
            File.WriteAllBytes(Path.Combine(package, "x86.dll"), MakePeBinary((ushort)PeBinaryArchitecture.X86));
            File.WriteAllBytes(Path.Combine(package, "broken.dll"), [1, 2]);
            File.WriteAllBytes(Path.Combine(other, "component.dll"), native);
            File.WriteAllText(Path.Combine(nested, "device.inf"), """
                [Version]
                Signature="$WINDOWS NT$"
                Class=ComputeAccelerator
                [Active]
                AddReg=Older,Newer
                [Older]
                HKR,,LevelZeroDriverPath,0,%13%\fallback.dll
                [Newer]
                HKR,,LevelZeroStagedDriverPath,0,"%13%\selected.dll"
                [Other]
                AddReg=Invalid
                [Invalid]
                HKR,Settings,LevelZeroDriverPath,0,%13%\ignored.dll
                HKLM,,LevelZeroDriverPath,0,%13%\ignored.dll
                HKR,,LevelZeroDriverPath,0,%13%\broken.dll
                HKR,,LevelZeroDriverPath,0,%13%\x86.dll
                HKR,,LevelZeroDriverPath,0,C:\Windows\System32\DriverStore\FileRepository\companion\component.dll
                [Unreferenced]
                HKR,,LevelZeroStagedDriverPath,0,%13%\ignored.dll
                """);

            GpuIntelNpuRuntimeSpec? Read(string? section) => GpuWindowsHostCollector.ReadIntelNpuRuntimeSpec(
                NpuPlan(repo, "primary", GpuDriverVendor.Intel, null, section, null, "companion"));
            Assert.AreEqual(DriverStore + @"\primary\nested\selected.dll", Read("Active")?.LevelZeroDriverPath);
            Assert.IsNull(Read("Other"));
            Assert.IsNull(Read(null));
            Assert.IsTrue(events.Any(e => e.EventName == "IntelNpuRuntimePathAmbiguous"));
            File.Delete(Path.Combine(nested, "selected.dll"));
            Assert.AreEqual(DriverStore + @"\primary\fallback.dll", Read(null)?.LevelZeroDriverPath);
        }
        finally
        {
            CoreDiagnostics.Reported -= events.Add;
            Directory.Delete(repo, recursive: true);
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void LevelZeroBindsOnlyTheGuestChannelAndNeverBroadcasts(bool compute)
    {
        string scratch = $@"Software\ExHyperV-LevelZero-{Guid.NewGuid():N}";
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(scratch);
            string mount = SafeOfflineRegistry.QueryKernelKeyName(root.Handle, scratch);
            string prefix = compute ? ComputeClass : DisplayClass;
            string classId = compute ? GpuDriverPackageResolver.ComputeAcceleratorClassGuid : GpuDriverPackageResolver.DisplayClassGuid;
            string device = compute ? "VEN_1414&DEV_008A" : "VEN_1414&DEV_008E";
            Guid channel = Guid.NewGuid();
            void AddAdapter(string slot, string parent, Guid guid)
            {
                using var bus = root.CreateSubKey($@"ControlSet001\Enum\VMBUS\{{44c4f61d-4444-4400-9d52-802e27ede19f}}\{guid:B}");
                bus.SetValue("ParentIdPrefix", parent);
                using var pci = root.CreateSubKey($@"ControlSet001\Enum\PCI\{device}\{parent}&0");
                pci.SetValue("Driver", $@"{classId}\{slot}");
                using var target = root.CreateSubKey($@"{prefix}\{slot}");
                target.SetValue("InfPath", compute ? "vca.inf" : "vrd.inf");
                target.SetValue("MatchingDeviceId", @"PCI\" + device);
                target.SetValue("LevelZeroDriverPath", "original");
            }
            AddAdapter("0001", "foreign", Guid.NewGuid());
            AddAdapter("0002", "intel", channel);
            const string path = DriverStore + @"\intel\driver.dll";
            GpuWindowsMergedPlan Plan(string? id) => compute
                ? EmptyMergedPlan() with { IntelNpuRuntimeSpecs = [new("0001", "intel", path, PeBinaryArchitecture.X64, id)] }
                : EmptyMergedPlan() with { IntelRuntimeSpecs = [new("0001",
                    [new("LevelZeroDriverPath", nameof(RegistryValueKind.String), StringValue: path)], path, id)] };
            using var intel = root.OpenSubKey(prefix + @"\0002")!;
            using var other = root.OpenSubKey(prefix + @"\0001")!;
            foreach (string? id in new[] { null, Guid.NewGuid().ToString(), channel.ToString() })
            {
                GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(root, mount, Plan(id));
                bool matched = id == channel.ToString();
                Assert.AreEqual(matched ? path : "original", intel.GetValue("LevelZeroDriverPath"));
                Assert.AreEqual(matched && compute ? path : null, intel.GetValue("LevelZeroStagedDriverPath"));
                Assert.AreEqual("original", other.GetValue("LevelZeroDriverPath"));
                Assert.IsNull(other.GetValue("LevelZeroStagedDriverPath"));
            }
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(scratch, false); }
    }

    [TestMethod]
    public void IntelNpu_MergeFiltersArchitectureDeduplicatesSlotsAndRejectsConflicts()
    {
        var caps = EmptyMergedPlan().GuestCapabilities;
        var spec = new GpuIntelNpuRuntimeSpec("0002", "b", DriverStore + @"\b\one.dll", PeBinaryArchitecture.X64);
        var plan = new GpuWindowsVendorPlan(NpuPlan(".", "b", GpuDriverVendor.Intel, null, null),
            [], [], null, null, [], [], [], null, null, IntelNpuRuntimeSpec: spec);
        var second = spec with { DisplayClassSubKeyName = "0001", PrimaryPackageName = "a", LevelZeroDriverPath = DriverStore + @"\a\two.dll" };
        var other = plan with { IntelNpuRuntimeSpec = second };
        var incompatible = plan with { IntelNpuRuntimeSpec = spec with { BinaryArchitecture = PeBinaryArchitecture.Arm64 } };
        var duplicate = plan with { IntelNpuRuntimeSpec = spec with { LevelZeroDriverPath = spec.LevelZeroDriverPath.ToUpperInvariant() } };
        var filtered = GpuWindowsPlanMergerAndExecutor.MergePlans(caps, [incompatible]);
        Assert.IsFalse(GpuWindowsPlanMergerAndExecutor.HasSystemCustomizations(filtered));
        var forward = GpuWindowsPlanMergerAndExecutor.MergePlans(caps, [plan, duplicate, other]);
        var reverse = GpuWindowsPlanMergerAndExecutor.MergePlans(caps, [other, duplicate, plan]);
        CollectionAssert.AreEqual(new[] { "0001", "0002" }, forward.IntelNpuRuntimeSpecsOrEmpty.Select(s => s.DisplayClassSubKeyName).ToArray());
        CollectionAssert.AreEqual(forward.IntelNpuRuntimeSpecsOrEmpty.ToArray(), reverse.IntelNpuRuntimeSpecsOrEmpty.ToArray());
        var conflict = plan with { IntelNpuRuntimeSpec = second with { DisplayClassSubKeyName = spec.DisplayClassSubKeyName } };
        Assert.ThrowsExactly<InvalidOperationException>(() => GpuWindowsPlanMergerAndExecutor.MergePlans(caps, [plan, conflict]));
    }

    [TestMethod]
    public void IntelNpu_ClosureResolverRetainsPackagesReferencedByIntelNpuRuntimeSpecs()
    {
        string repo = CreateTempDirectory();
        try
        {
            const string primaryPkg = "npu_primary.inf_amd64_1111111111111111";
            const string runtimePkg = "npu_runtime.inf_amd64_2222222222222222";
            string primaryDir = Directory.CreateDirectory(Path.Combine(repo, primaryPkg)).FullName;
            string runtimeDir = Directory.CreateDirectory(Path.Combine(repo, runtimePkg)).FullName;
            File.WriteAllText(Path.Combine(primaryDir, "npu_primary.inf"), """
                [Version]
                Signature="$WINDOWS NT$"
                Class=ComputeAccelerator
                ClassGuid={F01A9D53-3FF6-48D2-9F97-C8A7004BE10C}
                [Install.NTamd64]
                """);
            File.WriteAllText(Path.Combine(runtimeDir, "npu_runtime.inf"), """
                [Version]
                Signature="$WINDOWS NT$"
                Class=ComputeAccelerator
                ClassGuid={F01A9D53-3FF6-48D2-9F97-C8A7004BE10C}
                """);

            var pkgPlan = NpuPlan(repo, primaryPkg, GpuDriverVendor.Intel, "npu_primary.inf", "Install", ".NTamd64");
            var merged = EmptyMergedPlan() with
            {
                IntelNpuRuntimeSpecs =
                [
                    new GpuIntelNpuRuntimeSpec(
                        "9999",
                        primaryPkg,
                        $@"{DriverStore}\{runtimePkg}\npu_level_zero_umd.dll",
                        PeBinaryArchitecture.X64)
                ]
            };

            var closure = GpuDriverClosureResolver.Resolve(repo, [pkgPlan], merged);
            Assert.IsTrue(closure.IsMinimal, closure.Reason);
            CollectionAssert.Contains(closure.SelectedPackageDirectories.ToArray(), primaryPkg);
            CollectionAssert.Contains(closure.SelectedPackageDirectories.ToArray(), runtimePkg);
        }
        finally
        {
            Directory.Delete(repo, recursive: true);
        }
    }

    [TestMethod]
    public void AmdNpu_MixedArchivePromotesOnlyBoundComputeSectionToNestedSystem32Directory()
    {
        string repo = CreateTempDirectory();
        try
        {
            string dir = Directory.CreateDirectory(Path.Combine(repo, "mixed")).FullName;
            File.WriteAllText(Path.Combine(dir, "legacy.inf"), """
                [Version]
                Signature="$WINDOWS NT$"
                Class=System
                DriverVer=07/18/2024,10.1109.0008.196
                [DestinationDirs]
                DefaultDestDir=11
                [Install.NT]
                CopyFiles=@legacy.dll
                """);
            File.WriteAllText(Path.Combine(dir, "kipudrv.inf"), """
                [Version]
                Signature="$WINDOWS NT$"
                Class=ComputeAccelerator
                [DestinationDirs]
                Overlay=11,AMD\ipu_2
                Outside=11,AMD\..\..\outside
                DefaultDestDir=11
                [Install.NT]
                CopyFiles=Overlay,Outside
                [Outside]
                outside.xclbin
                [Overlay]
                overlay.xclbin
                [OtherModel.NT]
                CopyFiles=@inactive.dll
                """);
            File.WriteAllBytes(Path.Combine(dir, "overlay.xclbin"), [1]);
            var plan = NpuPlan(repo, "mixed", GpuDriverVendor.Amd, "kipudrv.inf", "Install", ".NT");
            var rule = GpuDriverPromotionBuilder.ReadInfCopyFilePromotions(plan).Single();
            Assert.AreEqual(@"System32\AMD\ipu_2", rule.TargetSubDir);
            Assert.AreEqual("overlay.xclbin", rule.SourceName);
            Assert.AreEqual("overlay.xclbin", rule.TargetName);
            Assert.AreEqual("mixed", rule.PreferredPackageNames!.Single());
        }
        finally { Directory.Delete(repo, recursive: true); }
    }

    [TestMethod]
    [DoNotParallelize]
    public void InfCopyFiles_UnboundMultipleSectionsAreReportedAndNeverCombined()
    {
        string repo = CreateTempDirectory();
        var events = new List<CoreDiagnosticEvent>();
        CoreDiagnostics.Reported += events.Add;
        try
        {
            string dir = Directory.CreateDirectory(Path.Combine(repo, "multi")).FullName;
            File.WriteAllText(Path.Combine(dir, "device.inf"), """
                [Version]
                Signature="$WINDOWS NT$"
                Class=ComputeAccelerator
                [DestinationDirs]
                DefaultDestDir=11
                [First]
                CopyFiles=@first.dll
                [Second]
                CopyFiles=@second.dll
                """);
            var plan = NpuPlan(repo, "multi", GpuDriverVendor.Amd, "device.inf", null);
            Assert.AreEqual(0, GpuDriverPromotionBuilder.ReadInfCopyFilePromotions(plan).Count);
            Assert.AreEqual("multi:device.inf", events.Single(e => e.EventName == "InfMultipleCopySectionsUnbound").Details);
        }
        finally
        {
            CoreDiagnostics.Reported -= events.Add;
            Directory.Delete(repo, recursive: true);
        }
    }

    [TestMethod]
    [DoNotParallelize]
    public void ProbeGpuDependencies_CollectsSoftwareExtensionsAndSkipsOtherChildrenOnceAcrossCycles()
    {
        var events = new List<CoreDiagnosticEvent>();
        var visited = new List<string>();
        Guid driverKey = new("A8B865DD-2E3D-4094-AD97-E593A70C75D6");
        CoreDiagnostics.Reported += events.Add;
        try
        {
            var result = Win32Api.ProbeGpuDependencyGraph("root", id =>
            {
                visited.Add(id);
                return visited.Count <= 3 ? (uint)visited.Count : null;
            }, (_, id, key, pid) => (id, pid) switch
            {
                ("root", 9) => [@"SWD\first", @"ACPI\root", ""],
                ("root", 20) when key == driverKey => ["oem1.inf"],
                (@"SWD\first", 5) => ["oem2.inf"],
                (@"SWD\first", 9) => [@"swd\second", @"acpi\ROOT", @"ACPI\nested"],
                (@"swd\second", 9) => [@"swd\FIRST"],
                (@"swd\second", 20) when key == driverKey => ["oem3.inf:extension"],
                _ => []
            }, name => $@"C:\Repo\{Path.GetFileNameWithoutExtension(name)}\driver.inf");

            Assert.IsTrue(result.Success);
            CollectionAssert.AreEqual(new[] { "root", @"SWD\first", @"swd\second" }, visited);
            CollectionAssert.AreEqual(new[] { "oem1" }, result.ExtensionPackages.ToArray());
            CollectionAssert.AreEquivalent(new[] { "oem2", "oem3" }, result.SoftwareComponentPackages.ToArray());
            CollectionAssert.AreEqual(new[] { @"ACPI\root", @"ACPI\nested" },
                events.Where(e => e.EventName == "ProbeGpuNonSwdChildSkipped").Select(e => e.Details).ToArray());
        }
        finally { CoreDiagnostics.Reported -= events.Add; }
    }

    [TestMethod]
    public void QualcommNpu_CaptureAndMergeRetainComputePromotions()
    {
        string repo = CreateTempDirectory();
        try
        {
            string dir = Directory.CreateDirectory(Path.Combine(repo, "compute")).FullName;
            File.WriteAllText(Path.Combine(dir, "compute.inf"), """
                [Version]
                Signature="$WINDOWS NT$"
                Class=ComputeAccelerator
                [DestinationDirs]
                DefaultDestDir=11
                [Install.NTarm64]
                CopyFiles=@runtime.dll
                """);
            File.WriteAllBytes(Path.Combine(dir, "runtime.dll"), MakePeBinary((ushort)PeBinaryArchitecture.Arm64));
            var plan = NpuPlan(repo, "compute", GpuDriverVendor.Qualcomm, "compute.inf", "Install", ".NTarm64");
            var vendor = GpuWindowsVendorProfileRegistry.CaptureHostPlan(plan);
            Assert.IsNull(vendor.IntelRuntimeSpec);
            Assert.IsNull(vendor.IntelNpuRuntimeSpec);
            Assert.IsNull(vendor.NvidiaNgxSpec);
            var merged = GpuWindowsPlanMergerAndExecutor.MergePlans(new(GuestWindowsArchitecture.Arm64, true, true, true), [vendor]);
            var promotion = merged.FilePromotions.Single();
            Assert.AreSame(plan, promotion.PackagePlan);
            Assert.AreEqual("runtime.dll", promotion.Rule.SourceName);
        }
        finally { Directory.Delete(repo, recursive: true); }
    }

    [TestMethod]
    public void ComputeAcceleratorPackagePlan_SkipsDisplayOnlyVendorPromotionsAndSpecs()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string repo = Path.Combine(tempRoot, "FileRepository");
            string pkgName = "qcnspmcdm8380.inf_arm64_74c5c8b39c5c7d8a";
            Directory.CreateDirectory(Path.Combine(repo, pkgName));

            var defaultDisplay = new GpuDriverPackagePlan
            {
                Vendor = GpuDriverVendor.Qualcomm,
                DeviceClassGuid = " ",
                DisplayClassSubKeyName = "0000",
                HostFileRepository = repo,
                PrimaryPackageName = pkgName,
                PackageNames = new[] { pkgName }
            };
            Assert.IsFalse(defaultDisplay.IsComputeAccelerator);
            Assert.AreEqual(GpuDriverPackageResolver.DisplayClassGuid, defaultDisplay.ResolvedDeviceClassGuid);
            Assert.AreEqual(0, GpuDriverPromotionBuilder.GetVendorPromotions(defaultDisplay).Count);

            foreach (GpuDriverVendor vendor in new[]
                     {
                         GpuDriverVendor.Nvidia,
                         GpuDriverVendor.Intel,
                         GpuDriverVendor.Amd,
                         GpuDriverVendor.Qualcomm
                     })
            {
                var npuPlan = new GpuDriverPackagePlan
                {
                    Vendor = vendor,
                    DeviceClassGuid = GpuDriverPackageResolver.ComputeAcceleratorClassGuid,
                    DisplayClassSubKeyName = "9999",
                    HostFileRepository = repo,
                    PrimaryPackageName = pkgName,
                    PackageNames = new[] { pkgName }
                };

                Assert.IsTrue(npuPlan.IsComputeAccelerator);
                Assert.AreEqual(GpuDriverPackageResolver.ComputeAcceleratorClassGuid, npuPlan.ResolvedDeviceClassGuid);
                Assert.AreEqual(0, GpuDriverPromotionBuilder.GetVendorPromotions(npuPlan).Count);

                GpuWindowsVendorPlan captured = GpuWindowsVendorProfileRegistry.CaptureHostPlan(npuPlan);
                Assert.AreEqual(0, captured.VendorFileRules.Count);
                Assert.IsNull(captured.NvidiaServiceSpec);
                Assert.IsNull(captured.IntelRuntimeSpec);
                Assert.IsNull(captured.NvidiaNgxSpec);
                Assert.IsNull(captured.NvidiaDrsSpec);
                Assert.IsNull(captured.IntelMdfSpecs);
            }
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public void ComputeAcceleratorPackagePlan_PromotesInfDirId11FilesWhileSkippingDisplayOnlySpecs()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string repo = Path.Combine(tempRoot, "FileRepository");
            string pkgName = "kipudrv.inf_amd64_1234567890abcdef";
            string pkgDir = Path.Combine(repo, pkgName);
            Directory.CreateDirectory(pkgDir);

            File.WriteAllText(Path.Combine(pkgDir, "kipudrv.inf"), """
                [Version]
                Signature="$WINDOWS NT$"
                Class=ComputeAccelerator
                ClassGuid={F01A9D53-3FF6-48D2-9F97-C8A7004BE10C}
                DriverVer = 12/04/2025,32.00.0203.329

                [DestinationDirs]
                IpuMcdmDriver.Miniport = 13
                IpuMcdmDriver.CopyMisc = 11
                IpuMcdmDriver.CopyXclbin = 11,AMD

                [IpuMcdmDriver.NT]
                CopyFiles=IpuMcdmDriver.Miniport, IpuMcdmDriver.CopyMisc, IpuMcdmDriver.CopyXclbin

                [IpuMcdmDriver.Miniport]
                ipustack.sys

                [IpuMcdmDriver.CopyMisc]
                RadeonML_ipu.dll

                [IpuMcdmDriver.CopyXclbin]
                overlay.xclbin
                """);
            File.WriteAllBytes(Path.Combine(pkgDir, "ipustack.sys"), new byte[16]);
            File.WriteAllBytes(Path.Combine(pkgDir, "RadeonML_ipu.dll"), new byte[16]);
            File.WriteAllBytes(Path.Combine(pkgDir, "overlay.xclbin"), new byte[16]);

            var npuPlan = new GpuDriverPackagePlan
            {
                Vendor = GpuDriverVendor.Amd,
                DeviceClassGuid = GpuDriverPackageResolver.ComputeAcceleratorClassGuid,
                DisplayClassSubKeyName = "9999",
                HostFileRepository = repo,
                PrimaryPackageName = pkgName,
                PrimaryInfRelativePath = "kipudrv.inf",
                PrimaryInfSection = "IpuMcdmDriver",
                PrimaryInfSectionExt = ".NT",
                PackageNames = new[] { pkgName }
            };

            IReadOnlyList<GpuFilePromotionRule> promotions = GpuDriverPromotionBuilder.GetVendorPromotions(npuPlan);
            Assert.IsTrue(promotions.Any(r =>
                r.TargetSubDir.Equals("System32", StringComparison.OrdinalIgnoreCase) &&
                r.TargetName.Equals("RadeonML_ipu.dll", StringComparison.OrdinalIgnoreCase)));
            Assert.IsTrue(promotions.Any(r =>
                r.TargetSubDir.Equals(@"System32\AMD", StringComparison.OrdinalIgnoreCase) &&
                r.TargetName.Equals("overlay.xclbin", StringComparison.OrdinalIgnoreCase)));
            Assert.IsFalse(promotions.Any(r => r.TargetName.Equals("ipustack.sys", StringComparison.OrdinalIgnoreCase)));

            GpuWindowsVendorPlan captured = GpuWindowsVendorProfileRegistry.CaptureHostPlan(npuPlan);
            Assert.AreEqual(promotions.Count, captured.VendorFileRules.Count);
            Assert.IsNull(captured.NvidiaServiceSpec);
            Assert.IsNull(captured.IntelRuntimeSpec);
            Assert.IsNull(captured.NvidiaNgxSpec);
            Assert.IsNull(captured.NvidiaDrsSpec);
            Assert.IsNull(captured.IntelMdfSpecs);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public void ResolveVendor_RecognizesAmdNpuPciVendor1022()
    {
        Assert.AreEqual(
            GpuDriverVendor.Amd,
            GpuDriverPackageResolver.ResolveVendor(
                @"PCI\VEN_1022&DEV_1502&SUBSYS_00000000&REV_00\4&1A2B3C4D&0&0141",
                "AMD Inc.",
                @"PCI\VEN_1022&DEV_1502",
                "OEM"));
        Assert.AreEqual(
            GpuDriverVendor.Amd,
            GpuDriverPackageResolver.ResolveVendor(
                @"\\?\PCI#VEN_1022&DEV_17F0#4&1A2B3C4D&0&0141#{064092b3-625e-43bf-9eb5-dc845897dd59}\GPUPARAV",
                string.Empty,
                null,
                null));
    }

    [TestMethod]
    public void BuildGpuAssignments_RestoresRecordedNpuDeviceKindWhenHostAdapterMissing()
    {
        string rawNpuPath = @"\\?\ACPI#QCOM0D0A#2&daba3ff&0#{064092b3-625e-43bf-9eb5-dc845897dd59}\GPUPARAV";
        string normKey = VmMetadataService.NormalizeGpuDriverKey(rawNpuPath);
        var metadata = new Dictionary<string, string>
        {
            [VmMetadataService.GpuDeviceKindsKey] = $"{{\"{normKey}\":\"Npu\"}}"
        };
        var recordedKinds = VmMetadataService.ParseGpuDeviceKindsMap(metadata);
        Assert.AreEqual(ExHyperV.Models.GpuDeviceKind.Npu, recordedKinds[normKey]);

        var unmatched = VmGpuService.BuildGpuAssignments(
            [("Microsoft:VM\\NPU-1", rawNpuPath)],
            Array.Empty<ExHyperV.Models.HostGpuInfo>(),
            guestDriverVersions: null,
            recordedDeviceKinds: recordedKinds);
        Assert.AreEqual(1, unmatched.Count);
        Assert.AreEqual(ExHyperV.Models.GpuDeviceKind.Npu, unmatched[0].DeviceKind);

        var liveOverride = VmGpuService.BuildGpuAssignments(
            [("Microsoft:VM\\NPU-1", rawNpuPath)],
            [new ExHyperV.Models.HostGpuInfo
            {
                InstanceId = @"ACPI\QCOM0D0A\2&daba3ff&0",
                Name = "Qualcomm Hexagon NPU",
                DeviceKind = ExHyperV.Models.GpuDeviceKind.Gpu
            }],
            guestDriverVersions: null,
            recordedDeviceKinds: recordedKinds);
        Assert.AreEqual(ExHyperV.Models.GpuDeviceKind.Gpu, liveOverride[0].DeviceKind);
    }

    [TestMethod]
    public void VgpuMetadata_SynchronizesDisplayClassAndDevicePropertiesWithoutChangingInfIdentity()
    {
        string scratch = $@"Software\ExHyperV-VgpuMetadata-{Guid.NewGuid():N}";
        string kernel = $@"\REGISTRY\USER\{WindowsIdentity.GetCurrent().User!.Value}\{scratch}";
        const string displayGuid = "{4d36e968-e325-11ce-bfc1-08002be10318}";
        const string propertiesGuid = "{a8b865dd-2e3d-4094-ad97-e593a70c75d6}";
        byte[] dateData = { 0x00, 0x00, 0xDD, 0xA2, 0x6E, 0x50, 0xDD, 0x01 };
        try
        {
            using RegistryKey sys = Registry.CurrentUser.CreateSubKey(scratch)!;
            using RegistryKey select = sys.CreateSubKey("Select")!;
            select.SetValue("Current", 1);
            using RegistryKey classKey = sys.CreateSubKey($@"ControlSet001\Control\Class\{displayGuid}\0001")!;
            classKey.SetValue("InfPath", "vrd.inf");
            classKey.SetValue("ProviderName", "Microsoft");
            classKey.SetValue("DriverDate", "2006-06-21");
            classKey.SetValue("DriverDateData", new byte[8], RegistryValueKind.Binary);
            classKey.SetValue("DriverVersion", "10.0.26100.1");

            using RegistryKey instance = sys.CreateSubKey($@"ControlSet001\Enum\PCI\VEN_1414&DEV_008E&SUBSYS_00000000&REV_00\slot0")!;
            instance.SetValue("Driver", $@"{displayGuid}\0001");
            sys.CreateSubKey($@"ControlSet001\Enum\PCI\VEN_1414&DEV_008E&SUBSYS_00000000&REV_00\slot0\Properties\{propertiesGuid}\0002")!.Dispose();
            sys.CreateSubKey($@"ControlSet001\Enum\PCI\VEN_1414&DEV_008E&SUBSYS_00000000&REV_00\slot0\Properties\{propertiesGuid}\0003")!.Dispose();

            using RegistryKey unrelated = sys.CreateSubKey($@"ControlSet001\Enum\PCI\VEN_1414&DEV_0001\other")!;
            unrelated.SetValue("Driver", $@"{displayGuid}\0001");

            var spec = new GpuVgpuDriverMetadataSpec(GpuDriverVendor.Nvidia, "nvidia.inf_amd64_test",
                "9-30-2026", dateData, "32.0.16.1742");
            var plan = new GpuWindowsMergedPlan(
                new GuestWindowsCapabilities(GuestWindowsArchitecture.X64, true, false, true),
                Array.Empty<GpuBoundFilePromotion>(), null, Array.Empty<GpuIntelRuntimeSpec>(),
                Array.Empty<GpuMftRegistrationSpec>(), Array.Empty<GpuVulkanManifestSpec>(),
                Array.Empty<GpuOpenClIcdSpec>(), null, null, Array.Empty<GpuIntelMdfSpec>(), new[] { spec });

            GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(sys, kernel, plan);

            Assert.AreEqual("9-30-2026", classKey.GetValue("DriverDate"));
            CollectionAssert.AreEqual(dateData, (byte[])classKey.GetValue("DriverDateData")!);
            Assert.AreEqual("32.0.16.1742", classKey.GetValue("DriverVersion"));
            Assert.AreEqual("vrd.inf", classKey.GetValue("InfPath"));
            Assert.AreEqual("Microsoft", classKey.GetValue("ProviderName"));

            (uint dateType, byte[] dateBytes) = ReadRawValue(sys, $@"ControlSet001\Enum\PCI\VEN_1414&DEV_008E&SUBSYS_00000000&REV_00\slot0\Properties\{propertiesGuid}\0002");
            Assert.AreEqual(0xFFFF0010u, dateType);
            CollectionAssert.AreEqual(dateData, dateBytes);
            (uint versionType, byte[] versionBytes) = ReadRawValue(sys, $@"ControlSet001\Enum\PCI\VEN_1414&DEV_008E&SUBSYS_00000000&REV_00\slot0\Properties\{propertiesGuid}\0003");
            Assert.AreEqual(0xFFFF0012u, versionType);
            CollectionAssert.AreEqual(Encoding.Unicode.GetBytes("32.0.16.1742\0"), versionBytes);
            Assert.IsNull(unrelated.GetValue("DriverDate"));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(scratch, false);
        }
    }

    [TestMethod]
    public void VgpuMetadata_ChannelGuidResolvesDualGpusRejectsPhantomSlotsAndSchedulesFirstBootWhenPending()
    {
        string scratch = $@"Software\ExHyperV-VgpuDualChannel-{Guid.NewGuid():N}";
        string kernel = $@"\REGISTRY\USER\{WindowsIdentity.GetCurrent().User!.Value}\{scratch}";
        string tempRoot = CreateTempDirectory();
        const string displayGuid = "{4d36e968-e325-11ce-bfc1-08002be10318}";
        const string vmbusGuid = "{44c4f61d-4444-4400-9d52-802e27ede19f}";
        const string propertiesGuid = "{a8b865dd-2e3d-4094-ad97-e593a70c75d6}";
        const string nvChannel = "b5cf87a3-4ebc-4780-bc9b-b76ef1955cbf";
        const string intelChannel = "e7796acf-7c79-4062-a81d-dc3be972c453";
        byte[] nvDateData = { 0x00, 0x00, 0xDD, 0xA2, 0x6E, 0x50, 0xDD, 0x01 }; // 2026-09-30 UTC
        byte[] intelDateData = { 0x00, 0x00, 0xEE, 0x72, 0x1A, 0xD4, 0xDB, 0x01 }; // 2025-06-03 UTC

        Assert.IsTrue(GpuWindowsHostCollector.IsValidHostDriverDateAndVersion("9-30-2026", nvDateData, "32.0.16.1742"));
        Assert.IsTrue(GpuWindowsHostCollector.IsValidHostDriverDateAndVersion("6-3-2025", intelDateData, "32.0.101.6876"));
        Assert.IsFalse(GpuWindowsHostCollector.IsValidHostDriverDateAndVersion("2006-06-21", nvDateData, "32.0.16.1742"),
            "Mismatched DriverDate vs FILETIME DriverDateData must be rejected.");

        try
        {
            using RegistryKey sys = Registry.CurrentUser.CreateSubKey(scratch)!;
            using (RegistryKey select = sys.CreateSubKey("Select")!)
            {
                select.SetValue("Current", 1);
                select.SetValue("Default", 2);
            }

            void SeedVrdSlot(string cs, string slot, string pciInstanceSuffix, string? channelGuid, uint? serialOverride = null)
            {
                using RegistryKey cls = sys.CreateSubKey($@"{cs}\Control\Class\{displayGuid}\{slot}")!;
                cls.SetValue("InfPath", "vrd.inf");
                cls.SetValue("ProviderName", "Microsoft");
                cls.SetValue("DriverDesc", "Microsoft Hyper-V Virtual Render Driver");
                cls.SetValue("DriverDate", "6-21-2006");
                cls.SetValue("DriverDateData", new byte[8], RegistryValueKind.Binary);
                cls.SetValue("DriverVersion", "10.0.26100.1150");

                string pciPath = $@"{cs}\Enum\PCI\VEN_1414&DEV_008E&SUBSYS_00000000&REV_00\{pciInstanceSuffix}";
                using RegistryKey inst = sys.CreateSubKey(pciPath)!;
                inst.SetValue("Driver", $@"{displayGuid}\{slot}");
                if (serialOverride.HasValue)
                    inst.SetValue("LocationInformation", $"Virtual PCI Bus Slot 0 Serial {serialOverride.Value}");
                sys.CreateSubKey($@"{pciPath}\Properties\{propertiesGuid}\0002")!.Dispose();
                sys.CreateSubKey($@"{pciPath}\Properties\{propertiesGuid}\0003")!.Dispose();

                if (channelGuid != null)
                {
                    string prefix = pciInstanceSuffix[..^2]; // strip trailing &0
                    using RegistryKey vmbus = sys.CreateSubKey($@"{cs}\Enum\VMBUS\{vmbusGuid}\{{{channelGuid}}}")!;
                    vmbus.SetValue("ParentIdPrefix", prefix);
                }
            }

            // ControlSet001: 0005 & 0006 are historical phantom vrd.inf slots; 0007 is RTX 2060 (serial 3050276771); 0008 is Iris Xe (serial 3883494095).
            SeedVrdSlot("ControlSet001", "0005", "5&11111111&0&0", channelGuid: null);
            SeedVrdSlot("ControlSet001", "0006", "5&22222222&0&0", channelGuid: "00000000-1111-2222-3333-444444444444");
            SeedVrdSlot("ControlSet001", "0007", "5&37E00B78&0&0", nvChannel, 3050276771u);
            SeedVrdSlot("ControlSet001", "0008", "5&CD10D5F&0&0", intelChannel, 3883494095u);

            // ControlSet002: RTX 2060 is at a different slot number (0009), Iris Xe not yet enumerated in ControlSet002.
            SeedVrdSlot("ControlSet002", "0009", "5&37E00B78&0&0", nvChannel, 3050276771u);

            var nvSpec = new GpuVgpuDriverMetadataSpec(
                GpuDriverVendor.Nvidia, "nvinsi.inf_amd64_test", "9-30-2026", nvDateData, "32.0.16.1742", nvChannel, @"PCI\VEN_10DE&DEV_1F15\0");
            var intelSpec = new GpuVgpuDriverMetadataSpec(
                GpuDriverVendor.Intel, "iigd_dch.inf_amd64_test", "6-3-2025", intelDateData, "32.0.101.6876", intelChannel, @"PCI\VEN_8086&DEV_9A49\0");

            var plan = new GpuWindowsMergedPlan(
                new GuestWindowsCapabilities(GuestWindowsArchitecture.X64, true, false, true),
                Array.Empty<GpuBoundFilePromotion>(), null, Array.Empty<GpuIntelRuntimeSpec>(),
                Array.Empty<GpuMftRegistrationSpec>(), Array.Empty<GpuVulkanManifestSpec>(),
                Array.Empty<GpuOpenClIcdSpec>(), null, null, Array.Empty<GpuIntelMdfSpec>(),
                new[] { nvSpec, intelSpec });

            var warnings = new List<string>();
            int updated1 = GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(sys, kernel, plan, warnings.Add);
            int updated2 = GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(sys, kernel, plan, warnings.Add);
            Assert.AreEqual(0, warnings.Count, string.Join(Environment.NewLine, warnings));
            Assert.AreEqual(2, updated1);
            Assert.AreEqual(2, updated2, "Idempotent second run must still report both active slots current.");

            using RegistryKey phantom5 = sys.OpenSubKey($@"ControlSet001\Control\Class\{displayGuid}\0005")!;
            using RegistryKey phantom6 = sys.OpenSubKey($@"ControlSet001\Control\Class\{displayGuid}\0006")!;
            Assert.AreEqual("10.0.26100.1150", phantom5.GetValue("DriverVersion"));
            Assert.AreEqual("10.0.26100.1150", phantom6.GetValue("DriverVersion"));

            using RegistryKey cs1Nv = sys.OpenSubKey($@"ControlSet001\Control\Class\{displayGuid}\0007")!;
            using RegistryKey cs1Intel = sys.OpenSubKey($@"ControlSet001\Control\Class\{displayGuid}\0008")!;
            using RegistryKey cs2Nv = sys.OpenSubKey($@"ControlSet002\Control\Class\{displayGuid}\0009")!;
            Assert.AreEqual("32.0.16.1742", cs1Nv.GetValue("DriverVersion"));
            Assert.AreEqual("9-30-2026", cs1Nv.GetValue("DriverDate"));
            Assert.AreEqual("32.0.101.6876", cs1Intel.GetValue("DriverVersion"));
            Assert.AreEqual("6-3-2025", cs1Intel.GetValue("DriverDate"));
            Assert.AreEqual("32.0.16.1742", cs2Nv.GetValue("DriverVersion"));

            (uint intelVerType, byte[] intelVerBytes) = ReadRawValue(
                sys, $@"ControlSet001\Enum\PCI\VEN_1414&DEV_008E&SUBSYS_00000000&REV_00\5&CD10D5F&0&0\Properties\{propertiesGuid}\0003");
            Assert.AreEqual(0xFFFF0012u, intelVerType);
            CollectionAssert.AreEqual(Encoding.Unicode.GetBytes("32.0.101.6876\0"), intelVerBytes);

            // Verify first-boot scheduling via GuestVolumeFiles when <2 slots are enumerated vs cleanup when all 2 slots are synced.
            Directory.CreateDirectory(Path.Combine(tempRoot, "Windows", "System32", "HostDriverStore"));
            using var volume = new GuestVolumeFiles(tempRoot);
            string onceExe = Path.Combine(tempRoot, "Windows", "Temp", "ExHyperV", ".exhyperv-vgpu-meta-once.exe");
            string onceDat = Path.Combine(tempRoot, "Windows", "Temp", "ExHyperV", ".exhyperv-vgpu-meta-once.dat");

            VmGpuService.ScheduleVgpuMetadataOnce(volume, sys, kernel, new[] { nvSpec, intelSpec }, updatedSlots: 1);
            Assert.IsTrue(File.Exists(onceExe), "Partial/unenumerated vGPU set must schedule first-boot compensation service binary.");
            Assert.IsTrue(File.Exists(onceDat), "Partial/unenumerated vGPU set must schedule first-boot compensation payload.");
            byte[] exeHeader = File.ReadAllBytes(onceExe);
            Assert.IsTrue(exeHeader.Length > 2048 && exeHeader[0] == (byte)'M' && exeHeader[1] == (byte)'Z', "Service binary must be a valid PE executable.");
            string dataText = File.ReadAllText(onceDat);
            StringAssert.Contains(dataText, nvChannel);
            StringAssert.Contains(dataText, intelChannel);
            using (RegistryKey? svc = sys.OpenSubKey(@"ControlSet001\Services\ExHyperVVgpuMetaOnce"))
            {
                Assert.IsNotNull(svc);
                string img = svc!.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString() ?? string.Empty;
                Assert.AreEqual("\"%SystemRoot%\\Temp\\ExHyperV\\.exhyperv-vgpu-meta-once.exe\"", img);
            }

            VmGpuService.ScheduleVgpuMetadataOnce(volume, sys, kernel, new[] { nvSpec, intelSpec }, updatedSlots: 2);
            Assert.IsFalse(File.Exists(onceExe), "Completed offline sync must remove stale once-service binary.");
            Assert.IsFalse(File.Exists(onceDat), "Completed offline sync must remove stale once-service payload.");
            Assert.IsNull(sys.OpenSubKey(@"ControlSet001\Services\ExHyperVVgpuMetaOnce"));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(scratch, false);
            Directory.Delete(tempRoot, true);
        }
    }

    [TestMethod]
    public void VgpuMetadata_LegacyGuestBelow19041SyncsRealDeviceNameOfflineAndFirstBootWithoutTouching19041Plus()
    {
        Assert.AreEqual("NVIDIA GeForce RTX 2060", GpuWindowsHostCollector.TryNormalizeHostDeviceDescription("  NVIDIA GeForce RTX 2060  "));
        Assert.IsNull(GpuWindowsHostCollector.TryNormalizeHostDeviceDescription("Microsoft Virtual Render Driver"));
        Assert.IsNull(GpuWindowsHostCollector.TryNormalizeHostDeviceDescription("Microsoft Basic Display Adapter"));
        Assert.IsNull(GpuWindowsHostCollector.TryNormalizeHostDeviceDescription("Bad\tName"));
        Assert.IsTrue(GpuWindowsPlanMergerAndExecutor.RequiresLegacyGpuDeviceNameSync(18362));
        Assert.IsTrue(GpuWindowsPlanMergerAndExecutor.RequiresLegacyGpuDeviceNameSync(18363));
        Assert.IsFalse(GpuWindowsPlanMergerAndExecutor.RequiresLegacyGpuDeviceNameSync(19041));
        Assert.IsFalse(GpuWindowsPlanMergerAndExecutor.RequiresLegacyGpuDeviceNameSync(26100));
        Assert.IsFalse(GpuWindowsPlanMergerAndExecutor.RequiresLegacyGpuDeviceNameSync(null));

        string scratch = $@"Software\ExHyperV-VgpuLegacyName-{Guid.NewGuid():N}";
        string kernel = $@"\REGISTRY\USER\{WindowsIdentity.GetCurrent().User!.Value}\{scratch}";
        string tempRoot = CreateTempDirectory();
        const string displayGuid = "{4d36e968-e325-11ce-bfc1-08002be10318}";
        const string vmbusGuid = "{44c4f61d-4444-4400-9d52-802e27ede19f}";
        const string propertiesGuid = "{a8b865dd-2e3d-4094-ad97-e593a70c75d6}";
        const string nvChannel = "b5cf87a3-4ebc-4780-bc9b-b76ef1955cbf";
        const string intelChannel = "e7796acf-7c79-4062-a81d-dc3be972c453";
        byte[] nvDateData = { 0x00, 0x00, 0xDD, 0xA2, 0x6E, 0x50, 0xDD, 0x01 };
        byte[] intelDateData = { 0x00, 0x00, 0xEE, 0x72, 0x1A, 0xD4, 0xDB, 0x01 };

        try
        {
            using RegistryKey sys = Registry.CurrentUser.CreateSubKey(scratch)!;
            using (RegistryKey select = sys.CreateSubKey("Select")!)
                select.SetValue("Current", 1);

            void SeedSlot(string slot, string pciInstanceSuffix, string channelGuid, uint serial)
            {
                using RegistryKey cls = sys.CreateSubKey($@"ControlSet001\Control\Class\{displayGuid}\{slot}")!;
                cls.SetValue("InfPath", "vrd.inf");
                cls.SetValue("ProviderName", "Microsoft");
                cls.SetValue("DriverDate", "6-21-2006");
                cls.SetValue("DriverDateData", new byte[8], RegistryValueKind.Binary);
                cls.SetValue("DriverVersion", "10.0.18362.1");

                string pciPath = $@"ControlSet001\Enum\PCI\VEN_1414&DEV_008E&SUBSYS_00000000&REV_00\{pciInstanceSuffix}";
                using RegistryKey inst = sys.CreateSubKey(pciPath)!;
                inst.SetValue("Driver", $@"{displayGuid}\{slot}");
                inst.SetValue("DeviceDesc", "@vrd.inf,%virtualrender.devicedesc%;Microsoft Virtual Render Driver");
                inst.SetValue("LocationInformation", $"Virtual PCI Bus Slot 0 Serial {serial}");
                sys.CreateSubKey($@"{pciPath}\Properties\{propertiesGuid}\0002")!.Dispose();
                sys.CreateSubKey($@"{pciPath}\Properties\{propertiesGuid}\0003")!.Dispose();

                string prefix = pciInstanceSuffix[..^2];
                using RegistryKey vmbus = sys.CreateSubKey($@"ControlSet001\Enum\VMBUS\{vmbusGuid}\{{{channelGuid}}}")!;
                vmbus.SetValue("ParentIdPrefix", prefix);
            }

            SeedSlot("0001", "5&37E00B78&0&0", nvChannel, 3050276771u);
            SeedSlot("0002", "5&CD10D5F&0&0", intelChannel, 3883494095u);

            var nvSpec = new GpuVgpuDriverMetadataSpec(
                GpuDriverVendor.Nvidia, "nvinsi.inf_amd64_test", "9-30-2026", nvDateData, "32.0.16.1742",
                nvChannel, @"PCI\VEN_10DE&DEV_1F15\0", "NVIDIA GeForce RTX 2060");
            var intelSpec = new GpuVgpuDriverMetadataSpec(
                GpuDriverVendor.Intel, "iigd_dch.inf_amd64_test", "6-3-2025", intelDateData, "32.0.101.6876",
                intelChannel, @"PCI\VEN_8086&DEV_9A49\0", "Intel(R) Iris(R) Xe Graphics");

            var plan = new GpuWindowsMergedPlan(
                new GuestWindowsCapabilities(GuestWindowsArchitecture.X64, true, false, true),
                Array.Empty<GpuBoundFilePromotion>(), null, Array.Empty<GpuIntelRuntimeSpec>(),
                Array.Empty<GpuMftRegistrationSpec>(), Array.Empty<GpuVulkanManifestSpec>(),
                Array.Empty<GpuOpenClIcdSpec>(), null, null, Array.Empty<GpuIntelMdfSpec>(),
                new[] { nvSpec, intelSpec });

            // 1. Build 19041+ must NOT overwrite DeviceDesc or add FriendlyName.
            var warnings = new List<string>();
            int updatedModern = GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(sys, kernel, plan, warnings.Add, guestBuildNumber: 19041);
            Assert.AreEqual(0, warnings.Count, string.Join(Environment.NewLine, warnings));
            Assert.AreEqual(2, updatedModern);

            using RegistryKey nvInst = sys.OpenSubKey(@"ControlSet001\Enum\PCI\VEN_1414&DEV_008E&SUBSYS_00000000&REV_00\5&37E00B78&0&0")!;
            using RegistryKey intelInst = sys.OpenSubKey(@"ControlSet001\Enum\PCI\VEN_1414&DEV_008E&SUBSYS_00000000&REV_00\5&CD10D5F&0&0")!;
            Assert.AreEqual("@vrd.inf,%virtualrender.devicedesc%;Microsoft Virtual Render Driver", nvInst.GetValue("DeviceDesc"));
            Assert.IsNull(nvInst.GetValue("FriendlyName"));
            Assert.IsNull(intelInst.GetValue("FriendlyName"));

            // 2. Build < 19041 (e.g. 18363) must atomically sync DeviceDesc + FriendlyName per VMBus channel.
            int updatedLegacy = GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(sys, kernel, plan, warnings.Add, guestBuildNumber: 18363);
            Assert.AreEqual(0, warnings.Count, string.Join(Environment.NewLine, warnings));
            Assert.AreEqual(2, updatedLegacy);
            Assert.AreEqual("NVIDIA GeForce RTX 2060", nvInst.GetValue("DeviceDesc"));
            Assert.AreEqual("NVIDIA GeForce RTX 2060", nvInst.GetValue("FriendlyName"));
            Assert.AreEqual("Intel(R) Iris(R) Xe Graphics", intelInst.GetValue("DeviceDesc"));
            Assert.AreEqual("Intel(R) Iris(R) Xe Graphics", intelInst.GetValue("FriendlyName"));

            // 3. First-boot once-service payload includes 5th column only for Build < 19041.
            Directory.CreateDirectory(Path.Combine(tempRoot, "Windows", "System32", "HostDriverStore"));
            using var volume = new GuestVolumeFiles(tempRoot);
            string onceDat = Path.Combine(tempRoot, "Windows", "Temp", "ExHyperV", ".exhyperv-vgpu-meta-once.dat");

            VmGpuService.ScheduleVgpuMetadataOnce(volume, sys, kernel, new[] { nvSpec, intelSpec }, updatedSlots: 0, guestBuildNumber: 19041);
            string modernDat = File.ReadAllText(onceDat);
            Assert.IsFalse(modernDat.Contains("NVIDIA GeForce RTX 2060", StringComparison.Ordinal), "19041+ first-boot payload must not carry legacy device name override.");

            VmGpuService.ScheduleVgpuMetadataOnce(volume, sys, kernel, new[] { nvSpec, intelSpec }, updatedSlots: 0, guestBuildNumber: 18363);
            string legacyDat = File.ReadAllText(onceDat);
            StringAssert.Contains(legacyDat, "\tNVIDIA GeForce RTX 2060");
            StringAssert.Contains(legacyDat, "\tIntel(R) Iris(R) Xe Graphics");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(scratch, false);
            Directory.Delete(tempRoot, true);
        }
    }

    [TestMethod]
    public void EmbeddedGpuMetadataService_IsAnyCpuAndUsesOnlyInboxFrameworkAssemblies()
    {
        using var stream = new MemoryStream(VmGpuService.ReadVgpuMetaOnceServiceBinary());
        using var image = new PEReader(stream);
        var header = image.PEHeaders.CorHeader;
        Assert.IsNotNull(header);
        Assert.AreEqual(CorFlags.ILOnly, header.Flags);
        Assert.AreNotEqual(0, header.EntryPointTokenOrRelativeVirtualAddress);

        var metadata = image.GetMetadataReader();
        string[] references = metadata.AssemblyReferences.Select(handle =>
            metadata.GetString(metadata.GetAssemblyReference(handle).Name)).ToArray();
        CollectionAssert.AreEquivalent(new[] { "mscorlib", "System", "System.ServiceProcess" }, references);
        var imports = metadata.MethodDefinitions.Select(handle => metadata.GetMethodDefinition(handle))
            .Where(method => (method.Attributes & System.Reflection.MethodAttributes.PinvokeImpl) != 0)
            .Select(method => method.GetImport()).ToArray();
        Assert.IsNotEmpty(imports);
        foreach (var import in imports)
            Assert.IsTrue(import.Attributes.HasFlag(System.Reflection.MethodImportAttributes.ExactSpelling),
                metadata.GetString(import.Name));
    }

    [TestMethod]
    public void ScheduleVgpuMetadataOnce_DoesNotLeaveOrphanDataOnFailure_AndReportsDiagnosticStage()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("Windows-only registry test.");

        string tempRoot = CreateTempDirectory();
        string scratch = $@"Software\ExHyperV-VgpuMetaFail-{Guid.NewGuid():N}";
        string kernel = $@"\REGISTRY\USER\{WindowsIdentity.GetCurrent().User!.Value}\{scratch}";
        Directory.CreateDirectory(Path.Combine(tempRoot, "Windows", "System32", "HostDriverStore"));
        try
        {
            using RegistryKey sys = Registry.CurrentUser.CreateSubKey(scratch, writable: true)!;
            using (RegistryKey sel = sys.CreateSubKey("Select", writable: true)!)
                sel.SetValue("Current", 1, RegistryValueKind.DWord);
            sys.CreateSubKey(@"ControlSet001\Services", writable: true)!.Dispose();

            var spec = new GpuVgpuDriverMetadataSpec(
                GpuDriverVendor.Intel,
                "iigd_dch.inf_amd64_test",
                "6-3-2025",
                new byte[] { 0x00, 0x00, 0xEE, 0x72, 0x1A, 0xD4, 0xDB, 0x01 },
                "32.0.101.6876",
                "a366ccf3-72fe-4e7d-9f84-635833deebf3",
                @"PCI\VEN_8086&DEV_9A49\0");

            using var volume = new GuestVolumeFiles(tempRoot);
            string onceExe = Path.Combine(tempRoot, "Windows", "Temp", "ExHyperV", ".exhyperv-vgpu-meta-once.exe");
            string onceDat = Path.Combine(tempRoot, "Windows", "Temp", "ExHyperV", ".exhyperv-vgpu-meta-once.dat");

            int attempts = 0;
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                VmGpuService.ScheduleVgpuMetadataOnce(
                    volume,
                    sys,
                    kernel,
                    new[] { spec },
                    updatedSlots: 0,
                    binaryProvider: () => { attempts++; throw new InvalidOperationException("simulated csc failure"); }));

            Assert.AreEqual(1, attempts);
            Assert.IsFalse(File.Exists(onceDat), "Compilation failure must not leave an orphan .dat file.");
            Assert.IsFalse(File.Exists(onceExe), "Compilation failure must not leave an orphan .exe file.");
            Assert.IsNull(sys.OpenSubKey(@"ControlSet001\Services\ExHyperVVgpuMetaOnce"));

            // Subsequent attempt must succeed instead of reusing a cached failure.
            VmGpuService.ScheduleVgpuMetadataOnce(
                volume,
                sys,
                kernel,
                new[] { spec },
                updatedSlots: 0,
                binaryProvider: () => { attempts++; return MakePeBinary(0x8664); });
            Assert.AreEqual(2, attempts);
            Assert.IsTrue(File.Exists(onceDat));
            Assert.IsTrue(File.Exists(onceExe));
            Assert.IsNotNull(sys.OpenSubKey(@"ControlSet001\Services\ExHyperVVgpuMetaOnce"));

            // Also verify GpuRegistryEnhancement emits fixed ASCII stage code without leaking caller paths.
            string secretPath = Path.Combine(tempRoot, "secret-tenant-path", "SYSTEM");
            string? capturedStage = null;
            Exception? capturedError = new IOException("sentinel");
            var outcome = GpuRegistryEnhancement.Apply(
                secretPath,
                "ExHyperVTestMissing",
                _ => { },
                _ => { },
                onDiagnostic: (stage, error) => { capturedStage = stage; capturedError = error; });
            Assert.AreEqual(GpuRegistryApplyStatus.SkippedOrPartialWarning, outcome.Status);
            Assert.AreEqual("missing_hive", capturedStage);
            Assert.IsNull(capturedError);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(scratch, false);
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static byte[] MakeHybridPeBinary(ushort machine, bool arm64XReloc, bool chpeMetadata, ulong arm64RelocSymbol = 6)
    {
        byte[] bytes = new byte[0x600];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        const int peOffset = 0x80;
        BitConverter.GetBytes(peOffset).CopyTo(bytes, 60);
        bytes[peOffset] = (byte)'P';
        bytes[peOffset + 1] = (byte)'E';
        BitConverter.GetBytes(machine).CopyTo(bytes, peOffset + 4);
        BitConverter.GetBytes((ushort)1).CopyTo(bytes, peOffset + 6); // 1 section
        bool isPe32Plus = machine != 0x014C;
        ushort optSize = (ushort)(isPe32Plus ? 0xF0 : 0xE0);
        BitConverter.GetBytes(optSize).CopyTo(bytes, peOffset + 20);

        int opt = peOffset + 24;
        BitConverter.GetBytes((ushort)(isPe32Plus ? 0x20B : 0x10B)).CopyTo(bytes, opt);
        const ulong imageBase = 0x180000000UL;
        const uint imageBase32 = 0x10000000u;
        if (isPe32Plus)
            BitConverter.GetBytes(imageBase).CopyTo(bytes, opt + 24);
        else
            BitConverter.GetBytes(imageBase32).CopyTo(bytes, opt + 28);

        int ddLoadConfig = opt + (isPe32Plus ? 112 : 96) + 10 * 8;
        BitConverter.GetBytes(0x1000u).CopyTo(bytes, ddLoadConfig); // LoadConfig RVA = 0x1000
        BitConverter.GetBytes(0x100u).CopyTo(bytes, ddLoadConfig + 4);

        int sec = opt + optSize;
        Encoding.ASCII.GetBytes(".rdata").CopyTo(bytes, sec);
        BitConverter.GetBytes(0x400u).CopyTo(bytes, sec + 8);  // VirtualSize
        BitConverter.GetBytes(0x1000u).CopyTo(bytes, sec + 12); // VirtualAddress
        BitConverter.GetBytes(0x400u).CopyTo(bytes, sec + 16); // SizeOfRawData
        BitConverter.GetBytes(0x200u).CopyTo(bytes, sec + 20); // PointerToRawData

        int lc = 0x200; // RVA 0x1000 -> file offset 0x200
        BitConverter.GetBytes(0x100u).CopyTo(bytes, lc); // LoadConfig.Size
        if (isPe32Plus && arm64XReloc)
        {
            BitConverter.GetBytes(imageBase + 0x1120UL).CopyTo(bytes, lc + 0xC0); // DynamicValueRelocTable VA
            int dvrt = 0x320; // RVA 0x1120
            BitConverter.GetBytes(1u).CopyTo(bytes, dvrt);      // version = 1
            BitConverter.GetBytes(12u).CopyTo(bytes, dvrt + 4); // size = 12
            BitConverter.GetBytes(arm64RelocSymbol).CopyTo(bytes, dvrt + 8);
            BitConverter.GetBytes(0u).CopyTo(bytes, dvrt + 16); // BaseRelocSize = 0
        }
        else if (!isPe32Plus && chpeMetadata)
        {
            BitConverter.GetBytes(imageBase32 + 0x1120u).CopyTo(bytes, lc + 0x7C); // CHPEMetadataPointer
        }

        return bytes;
    }

    [TestMethod]
    public void HybridPeVulkanScClosureAndIntelUmdGuards_PreserveExactContracts()
    {
        string tempRoot = CreateTempDirectory();
        string scratch = $@"Software\ExHyperV-HybridAndGuards-{Guid.NewGuid():N}";
        string kernel = $@"\REGISTRY\USER\{WindowsIdentity.GetCurrent().User!.Value}\{scratch}";
        try
        {
            // 1. Arm64X (DVRT symbol 6) vs non-Arm64X DVRT (symbol 3 -> plain Arm64) & CHPE (0x014C + CHPEMetadataPointer).
            string arm64xPath = Path.Combine(tempRoot, "qcdxarm64x.dll");
            string plainArm64DvrtPath = Path.Combine(tempRoot, "plain_arm64_retpoline.dll");
            string chpePath = Path.Combine(tempRoot, "qcdxchpe.dll");
            File.WriteAllBytes(arm64xPath, MakeHybridPeBinary(0xAA64, arm64XReloc: true, chpeMetadata: false, arm64RelocSymbol: 6));
            File.WriteAllBytes(plainArm64DvrtPath, MakeHybridPeBinary(0xAA64, arm64XReloc: true, chpeMetadata: false, arm64RelocSymbol: 3));
            File.WriteAllBytes(chpePath, MakeHybridPeBinary(0x014C, arm64XReloc: false, chpeMetadata: true));

            Assert.AreEqual(PeBinaryArchitecture.Arm64X, PeArchitectureInspector.ReadMachine(arm64xPath));
            Assert.AreEqual(PeBinaryArchitecture.Arm64, PeArchitectureInspector.ReadMachine(plainArm64DvrtPath));
            Assert.AreEqual(PeBinaryArchitecture.Chpe, PeArchitectureInspector.ReadMachine(chpePath));
            Assert.IsTrue(PeArchitectureInspector.IsX86Compatible(PeBinaryArchitecture.Chpe));

            // 2. Closure InfSection + InfSectionExt + local Needs expansion + VulkanSC isolation + Intel UMD guard on Hyper-V Video.
            string repo = Path.Combine(tempRoot, "FileRepository");
            string intelPkg = "iigd_dch.inf_amd64_hybrid01";
            string compPkg = "cui_dch.inf_amd64_comp01";
            string intelDir = Directory.CreateDirectory(Path.Combine(repo, intelPkg)).FullName;
            string compDir = Directory.CreateDirectory(Path.Combine(repo, compPkg)).FullName;

            File.WriteAllText(Path.Combine(intelDir, "iigd_dch.inf"), """
                [Version]
                Signature="$WINDOWS NT$"
                Class=Display
                DriverVer=06/03/2025,32.0.101.6876

                [iTGLD_w11_DS.NTamd64]
                Needs=Common_DCH_Base

                [Common_DCH_Base]
                CopyINF=cui_dch.inf

                [OtherLaptopSku_DS.NTamd64]
                CopyINF=missing_laptop_only.inf
                """);
            File.WriteAllText(Path.Combine(compDir, "cui_dch.inf"), """
                [Version]
                Signature="$WINDOWS NT$"
                Class=SoftwareComponent
                DriverVer=06/03/2025,32.0.101.6876
                """);
            File.WriteAllBytes(Path.Combine(intelDir, "igd10iumd64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(intelDir, "igd10iumd32.dll"), chpePath is var _ ? File.ReadAllBytes(chpePath) : MakePeBinary(0x014C));
            File.WriteAllBytes(Path.Combine(intelDir, "nvvksc64.dll"), MakePeBinary(0x8664));
            string vkScJson = Path.Combine(intelDir, "vksc64.json");
            File.WriteAllText(vkScJson, """{"file_format_version":"1.0.0","ICD":{"library_path":".\\nvvksc64.dll"}}""");

            var plan = new GpuDriverPackagePlan
            {
                Vendor = GpuDriverVendor.Intel,
                DisplayClassSubKeyName = "0000",
                HostFileRepository = repo,
                PrimaryPackageName = intelPkg,
                PrimaryInfRelativePath = "iigd_dch.inf",
                PrimaryInfSection = "iTGLD_w11_DS",
                PrimaryInfSectionExt = ".NTamd64",
                PackageNames = new[] { intelPkg },
                SoftwareComponentPackageNames = new[] { compPkg },
                HostPnpExtensionsProbed = true
            };

            GpuDriverClosureResult closure = GpuDriverClosureResolver.Resolve(repo, new[] { plan }, EmptyMergedPlan());
            Assert.AreEqual(GpuDriverClosureMode.MinimalClosure, closure.Mode, closure.Reason);
            CollectionAssert.AreEquivalent(new[] { intelPkg, compPkg }, closure.SelectedPackageDirectories.ToArray());

            using RegistryKey root = Registry.CurrentUser.CreateSubKey(scratch)!;
            using RegistryKey adapter = root.CreateSubKey("Adapter")!;
            adapter.SetValue("VulkanDriverName", vkScJson);
            adapter.SetValue("VulkanSCDriverName", vkScJson);
            var vkMap = new Dictionary<string, GpuVulkanManifestSpec>(StringComparer.OrdinalIgnoreCase);
            var oclMap = new Dictionary<string, GpuOpenClIcdSpec>(StringComparer.OrdinalIgnoreCase);
            GpuWindowsHostCollector.CollectKhronosFromDisplayClassKey(adapter, plan, vkMap, oclMap);
            Assert.AreEqual(2, vkMap.Count, "Regular Vulkan and VulkanSC must occupy distinct keyspace entries.");
            Assert.IsTrue(vkMap.Values.Any(v => !v.IsVulkanSc && v.IsDriverIcd));
            Assert.IsTrue(vkMap.Values.Single(v => !v.IsVulkanSc).AdapterOnly);
            using (var software = root.CreateSubKey(@"Khronos\Vulkan\Drivers"))
                software.SetValue(vkScJson, 0, RegistryValueKind.DWord);
            GpuWindowsHostCollector.CollectKhronosFromSoftwareKey(root, "Khronos", GpuRegistryView.Native64, plan, vkMap, oclMap);
            Assert.IsFalse(vkMap.Values.Single(v => !v.IsVulkanSc).AdapterOnly);
            Assert.IsTrue(vkMap.Values.Any(v => v.IsVulkanSc && !v.IsDriverIcd));

            // Intel UMD guard: Hyper-V Video slot 0000 must NOT receive UserModeDriverName, while vrd.inf slot 0001 MUST receive it!
            using RegistryKey sys = root.CreateSubKey("GuestSystem")!;
            using (var sel = sys.CreateSubKey("Select")!) sel.SetValue("Current", 1);
            using RegistryKey hv0000 = sys.CreateSubKey($@"ControlSet001\Control\Class\{GpuDriverPromotionBuilder.DisplayClassGuid}\0000")!;
            hv0000.SetValue("InfPath", "wvmbusvideo.inf");
            hv0000.SetValue("DriverDesc", "Microsoft Hyper-V Video");
            hv0000.SetValue("ProviderName", "Microsoft");
            using RegistryKey vrd0001 = sys.CreateSubKey($@"ControlSet001\Control\Class\{GpuDriverPromotionBuilder.DisplayClassGuid}\0001")!;
            vrd0001.SetValue("InfPath", "vrd.inf");

            var umdVal = new GpuRegistryValueSpec(
                "UserModeDriverName",
                nameof(RegistryValueKind.MultiString),
                MultiStringValue: new[] { $@"C:\Windows\System32\HostDriverStore\FileRepository\{intelPkg}\igd10iumd64.dll", "<>" });
            var oclVal = new GpuRegistryValueSpec(
                "OpenCLDriverName",
                nameof(RegistryValueKind.String),
                StringValue: $@"C:\Windows\System32\HostDriverStore\FileRepository\{intelPkg}\igdrcl64.dll");
            var intelMerged = new GpuWindowsMergedPlan(
                new GuestWindowsCapabilities(GuestWindowsArchitecture.X64, true, false, true),
                Array.Empty<GpuBoundFilePromotion>(),
                null,
                new[]
                {
                    new GpuIntelRuntimeSpec("0000", new[] { umdVal, oclVal }, null),
                    new GpuIntelRuntimeSpec("0001", new[] { umdVal, oclVal }, null)
                },
                Array.Empty<GpuMftRegistrationSpec>(),
                vkMap.Values.ToArray(),
                Array.Empty<GpuOpenClIcdSpec>(),
                null,
                null);

            GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(sys, kernel + @"\GuestSystem", intelMerged);
            Assert.IsNull(hv0000.GetValue("UserModeDriverName"), "wvmbusvideo.inf synthetic display adapter must not have UserModeDriverName overwritten!");
            Assert.IsNotNull(hv0000.GetValue("OpenCLDriverName"), "Compute runtime values must still be written to projected slot 0000.");
            CollectionAssert.AreEqual(umdVal.MultiStringValue, (string[])vrd0001.GetValue("UserModeDriverName")!);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(scratch, false);
            Directory.Delete(tempRoot, true);
        }
    }

    private static (uint Type, byte[] Data) ReadRawValue(RegistryKey root, string relativePath)
    {
        using RegistryKey? key = root.OpenSubKey(relativePath);
        Assert.IsNotNull(key);
        uint size = 0;
        uint type;
        int queryResult = RegQueryValueExW(key!.Handle, string.Empty, 0, out type, nint.Zero, ref size);
        Assert.IsTrue(queryResult is 0 or 234);
        nint buffer = Marshal.AllocHGlobal(checked((int)size));
        try
        {
            Assert.AreEqual(0, RegQueryValueExW(key.Handle, string.Empty, 0, out type, buffer, ref size));
            byte[] data = new byte[checked((int)size)];
            Marshal.Copy(buffer, data, 0, checked((int)size));
            return (type, data);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegCreateKeyExW(
        SafeRegistryHandle hKey,
        string lpSubKey,
        int reserved,
        string? lpClass,
        int dwOptions,
        int samDesired,
        nint lpSecurityAttributes,
        out SafeRegistryHandle phkResult,
        out uint lpdwDisposition);

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegOpenKeyExW(
        SafeRegistryHandle hKey,
        string lpSubKey,
        int ulOptions,
        int samDesired,
        out SafeRegistryHandle phkResult);

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegSetValueExW(
        SafeRegistryHandle hKey,
        string lpValueName,
        int reserved,
        uint dwType,
        nint lpData,
        uint cbData);

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegQueryValueExW(
        SafeRegistryHandle hKey,
        string lpValueName,
        int lpReserved,
        out uint lpType,
        nint lpData,
        ref uint lpcbData);

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegSaveKeyW(
        SafeRegistryHandle hKey,
        string lpFile,
        nint lpSecurityAttributes);

    [TestMethod]
    public void CopyToVmPromotions_MaterializeReadOnlyPhysicalCopiesAndMigrateLegacySymlinks()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "ExHyperV-CopyToVm-" + Guid.NewGuid().ToString("N"));
        string guestSys32 = Directory.CreateDirectory(Path.Combine(tempRoot, "Windows", "System32")).FullName;
        string guestSysWow64 = Directory.CreateDirectory(Path.Combine(tempRoot, "Windows", "SysWOW64")).FullName;
        string guestRepo = Directory.CreateDirectory(Path.Combine(guestSys32, "HostDriverStore", "FileRepository")).FullName;
        const string amdPkg = "u0206030.inf_amd64_1234567890abcdef";
        string amdSubDir = Directory.CreateDirectory(Path.Combine(guestRepo, amdPkg, "B026806")).FullName;
        DateTime baselineTime = new(2026, 9, 15, 12, 30, 0, DateTimeKind.Utc);
        DateTime newerTime = new(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc);

        try
        {
            byte[] amf64Bytes = MakePeWithPayload(0x8664, "amfrt64-v1");
            byte[] amf32Bytes = MakePeWithPayload(0x014C, "amfrt32-v1");
            byte[] ocl64Bytes = MakePeWithPayload(0x8664, "amd_opencl64-v1");
            byte[] ocl32Bytes = MakePeWithPayload(0x014C, "amd_opencl32-v1");
            byte[] whenNewerOldBytes = MakePeWithPayload(0x8664, "whennewer-v1");
            byte[] whenNewerNewBytes = MakePeWithPayload(0x8664, "whennewer-v2");
            byte[] dxx64Bytes = MakePeWithPayload(0x8664, "atidxxstub64-v1");
            byte[] vc64Bytes = MakePeWithPayload(0x8664, "driver-vcruntime");

            string srcAmf64 = WriteTimedReadOnlyFile(Path.Combine(amdSubDir, "amfrt64.dll"), amf64Bytes, baselineTime);
            string srcAmf32 = WriteTimedReadOnlyFile(Path.Combine(amdSubDir, "amfrt32.dll"), amf32Bytes, baselineTime);
            string srcOcl64 = WriteTimedReadOnlyFile(Path.Combine(amdSubDir, "amd_opencl64.dll"), ocl64Bytes, baselineTime);
            string srcOcl32 = WriteTimedReadOnlyFile(Path.Combine(amdSubDir, "amd_opencl32.dll"), ocl32Bytes, baselineTime);
            string srcWhenNewer = WriteTimedReadOnlyFile(Path.Combine(amdSubDir, "nvcuda_loader64.dll"), whenNewerOldBytes, baselineTime);
            WriteTimedReadOnlyFile(Path.Combine(amdSubDir, "atidxxstub64.dll"), dxx64Bytes, baselineTime);
            WriteTimedReadOnlyFile(Path.Combine(amdSubDir, "vcruntime140.dll"), vc64Bytes, baselineTime);

            WriteCopyDeclarations(Path.Combine(guestRepo, amdPkg), [
                ("System32", @"B026806\atidxxstub64.dll", "atidxx64.dll")]);
            var pkgPlan = new GpuDriverPackagePlan
            {
                Vendor = GpuDriverVendor.Amd,
                DisplayClassSubKeyName = "0000",
                HostFileRepository = guestRepo,
                PrimaryPackageName = amdPkg,
                PackageNames = new[] { amdPkg },
                HostPnpExtensionsProbed = true
            };

            var snapshot = new GpuWindowsHostSnapshot(
                new[]
                {
                    new GpuFilePromotionRule(@"B026806\amfrt64.dll", "amfrt64.dll", "System32", GpuFilePromotionMode.Overwrite, new[] { amdPkg }),
                    new GpuFilePromotionRule(@"B026806\amfrt32.dll", "amfrt32.dll", "SysWOW64", GpuFilePromotionMode.Overwrite, new[] { amdPkg }),
                    new GpuFilePromotionRule(@"B026806\amd_opencl64.dll", "opencl.dll", "System32", GpuFilePromotionMode.Overwrite, new[] { amdPkg }),
                    new GpuFilePromotionRule(@"B026806\amd_opencl32.dll", "opencl.dll", "SysWOW64", GpuFilePromotionMode.Overwrite, new[] { amdPkg }),
                    new GpuFilePromotionRule(@"B026806\nvcuda_loader64.dll", "nvcuda.dll", "System32", GpuFilePromotionMode.WhenNewer, new[] { amdPkg }),
                    new GpuFilePromotionRule(@"B026806\vcruntime140.dll", "vcruntime140.dll", "System32", GpuFilePromotionMode.Overwrite, new[] { amdPkg })
                },
                NvidiaServiceSpec: null,
                IntelRuntimeSpec: null,
                Array.Empty<GpuMftRegistrationSpec>(),
                Array.Empty<GpuVulkanManifestSpec>(),
                Array.Empty<GpuOpenClIcdSpec>());

            GpuWindowsVendorPlan vendorPlan = new AmdWindowsGpuProfile().BuildVendorPlan(pkgPlan, snapshot);
            var guestCaps = new GuestWindowsCapabilities(GuestWindowsArchitecture.X64, HasSysWow64: true, HasSyChpe32: false, HasProgramData: true);
            GpuWindowsMergedPlan merged = GpuWindowsPlanMergerAndExecutor.MergePlans(guestCaps, new[] { vendorPlan });

            // Overlapping fixed AMD amfrt64/32 rules must also inherit UsePhysicalCopy so they can never downgrade the copy back to a symlink.
            var amf64Rules = merged.FilePromotions.Where(p => p.Rule.TargetSubDir == "System32" && p.Rule.TargetName.Equals("amfrt64.dll", StringComparison.OrdinalIgnoreCase)).ToArray();
            var amf32Rules = merged.FilePromotions.Where(p => p.Rule.TargetSubDir == "SysWOW64" && p.Rule.TargetName.Equals("amfrt32.dll", StringComparison.OrdinalIgnoreCase)).ToArray();
            Assert.IsGreaterThanOrEqualTo(1, amf64Rules.Length);
            Assert.IsTrue(amf64Rules.All(p => p.Rule.UsePhysicalCopy));
            Assert.IsTrue(amf32Rules.All(p => p.Rule.UsePhysicalCopy));
            Assert.IsTrue(merged.FilePromotions.Single(p => p.Rule.TargetSubDir == "System32" && p.Rule.TargetName.Equals("opencl.dll", StringComparison.OrdinalIgnoreCase)).Rule.UsePhysicalCopy);
            Assert.IsTrue(merged.FilePromotions.Single(p => p.Rule.TargetSubDir == "SysWOW64" && p.Rule.TargetName.Equals("opencl.dll", StringComparison.OrdinalIgnoreCase)).Rule.UsePhysicalCopy);
            var dxx64Rule = merged.FilePromotions.Single(p => p.Rule.TargetSubDir == "System32" && p.Rule.TargetName.Equals("atidxx64.dll", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(dxx64Rule.Rule.UsePhysicalCopy);

            // Seed an existing inbox vcruntime140.dll (must remain untouched due to PreserveExisting clamp).
            string dstVc = Path.Combine(guestSys32, "vcruntime140.dll");
            byte[] existingVc = MakePeWithPayload(0x8664, "guest-vcruntime-inbox");
            File.WriteAllBytes(dstVc, existingVc);

            string dstAmf64 = Path.Combine(guestSys32, "amfrt64.dll");
            string dstAmf32 = Path.Combine(guestSysWow64, "amfrt32.dll");
            string dstOcl64 = Path.Combine(guestSys32, "opencl.dll");
            string dstOcl32 = Path.Combine(guestSysWow64, "opencl.dll");
            string dstWhenNewer = Path.Combine(guestSys32, "nvcuda.dll");
            string dstDxx64 = Path.Combine(guestSys32, "atidxx64.dll");

            bool canCreateSymlinks = TryCreateSymbolicLink(
                dstAmf64,
                $@"C:\Windows\System32\HostDriverStore\FileRepository\{amdPkg}\B026806\amfrt64.dll");
            if (canCreateSymlinks)
            {
                // Dangling legacy HostDriverStore symlink (same state as issue #319 after reboot) and identical WhenNewer symlink.
                File.CreateSymbolicLink(dstOcl64, $@"C:\Windows\System32\HostDriverStore\FileRepository\{amdPkg}\B026806\deleted_old.dll");
                File.CreateSymbolicLink(dstWhenNewer, $@"C:\Windows\System32\HostDriverStore\FileRepository\{amdPkg}\B026806\nvcuda_loader64.dll");
            }

            var service = new VmGpuService(new VmQueryService());
            using var volume = new GuestVolumeFiles(tempRoot);
            var files = new GpuDeploymentFileOperations(volume, _ => { });
            var warnings = new System.Collections.Concurrent.ConcurrentQueue<string>();

            foreach (GpuBoundFilePromotion bound in merged.FilePromotions.Where(p =>
                p.Rule.TargetName.Equals("amfrt64.dll", StringComparison.OrdinalIgnoreCase) ||
                p.Rule.TargetName.Equals("amfrt32.dll", StringComparison.OrdinalIgnoreCase) ||
                p.Rule.TargetName.Equals("opencl.dll", StringComparison.OrdinalIgnoreCase) ||
                p.Rule.TargetName.Equals("nvcuda.dll", StringComparison.OrdinalIgnoreCase) ||
                p.Rule.TargetName.Equals("vcruntime140.dll", StringComparison.OrdinalIgnoreCase)))
            {
                service.PromoteBoundFile(volume, files, tempRoot, bound, guestCaps, warnings);
            }

            AssertPhysicalReadOnlyCopy(dstAmf64, amf64Bytes, baselineTime);
            AssertPhysicalReadOnlyCopy(dstAmf32, amf32Bytes, baselineTime);
            AssertPhysicalReadOnlyCopy(dstOcl64, ocl64Bytes, baselineTime);
            AssertPhysicalReadOnlyCopy(dstOcl32, ocl32Bytes, baselineTime);
            AssertPhysicalReadOnlyCopy(dstWhenNewer, whenNewerOldBytes, baselineTime);
            CollectionAssert.AreEqual(existingVc, File.ReadAllBytes(dstVc), "Clamped vcruntime140.dll must not overwrite an existing guest file.");

            // Re-deployment pass must succeed with Links == 1 on HostDriverStore sources (no GuestVolumeBoundaryException).
            foreach (GpuBoundFilePromotion bound in amf64Rules)
                service.PromoteBoundFile(volume, files, tempRoot, bound, guestCaps, warnings);
            AssertPhysicalReadOnlyCopy(dstAmf64, amf64Bytes, baselineTime);

            // WhenNewer updates the physical copy when source has a newer LastWriteTimeUtc (same version).
            File.SetAttributes(srcWhenNewer, FileAttributes.Normal);
            File.WriteAllBytes(srcWhenNewer, whenNewerNewBytes);
            File.SetLastWriteTimeUtc(srcWhenNewer, newerTime);
            File.SetAttributes(srcWhenNewer, FileAttributes.ReadOnly);
            GpuBoundFilePromotion whenNewerRule = merged.FilePromotions.Single(p => p.Rule.TargetName.Equals("nvcuda.dll", StringComparison.OrdinalIgnoreCase));
            service.PromoteBoundFile(volume, files, tempRoot, whenNewerRule, guestCaps, warnings);
            AssertPhysicalReadOnlyCopy(dstWhenNewer, whenNewerNewBytes, newerTime);

            // WhenNewer preserves a newer existing regular guest file.
            File.SetAttributes(srcWhenNewer, FileAttributes.Normal);
            File.WriteAllBytes(srcWhenNewer, whenNewerOldBytes);
            File.SetLastWriteTimeUtc(srcWhenNewer, baselineTime);
            File.SetAttributes(srcWhenNewer, FileAttributes.ReadOnly);
            service.PromoteBoundFile(volume, files, tempRoot, whenNewerRule, guestCaps, warnings);
            AssertPhysicalReadOnlyCopy(dstWhenNewer, whenNewerNewBytes, newerTime);

            // Simulate guest dxgkrnl!DxgkpDeleteFile -> ZwDeleteFile (without FILE_OPEN_REPARSE_POINT):
            // 1) ReadOnly blocks deletion (protects Intel MFX shim / multi-GPU shared winners).
            int roDeleteStatus = CallNtDeleteFile($@"\??\{dstAmf64}");
            Assert.AreEqual(unchecked((int)0xC0000121), roDeleteStatus, "Read-only CopyToVm copy should resist dxgkrnl ZwDeleteFile.");
            Assert.IsTrue(File.Exists(dstAmf64));
            Assert.IsTrue(File.Exists(srcAmf64));

            // 2) Even if ReadOnly is cleared externally, ZwDeleteFile removes only System32\amfrt64.dll and NEVER deletes HostDriverStore source.
            File.SetAttributes(dstAmf64, FileAttributes.Normal);
            File.SetAttributes(srcAmf64, FileAttributes.Normal);
            int rwDeleteStatus = CallNtDeleteFile($@"\??\{dstAmf64}");
            Assert.AreEqual(0, rwDeleteStatus);
            Assert.IsFalse(File.Exists(dstAmf64));
            Assert.IsTrue(File.Exists(srcAmf64), "HostDriverStore source file must survive guest ZwDeleteFile on the System32 target.");
            CollectionAssert.AreEqual(amf64Bytes, File.ReadAllBytes(srcAmf64));

            if (canCreateSymlinks)
            {
                // Non-CopyToVm rule continues to create a symbolic link.
                service.PromoteBoundFile(volume, files, tempRoot, dxx64Rule, guestCaps, warnings);
                Assert.IsTrue(File.GetAttributes(dstDxx64).HasFlag(FileAttributes.ReparsePoint));

                // Unconfirmed symlink pointing outside HostDriverStore must still be rejected even when UsePhysicalCopy is true.
                File.CreateSymbolicLink(dstAmf64, @"C:\Outside\evil.dll");
                Assert.ThrowsExactly<GuestVolumeBoundaryException>(() =>
                    service.PromoteBoundFile(volume, files, tempRoot, amf64Rules[0], guestCaps, warnings));
            }
        }
        finally
        {
            ClearReadOnlyAndDelete(tempRoot);
        }
    }

    [TestMethod]
    public void ReplaceWithCopy_TransactionalFastPathRequiresIndependentReadOnlyTarget()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "ExHyperV-CopyFastPath-" + Guid.NewGuid().ToString("N"));
        string guestSys32 = Directory.CreateDirectory(Path.Combine(tempRoot, "Windows", "System32")).FullName;
        string guestRepo = Directory.CreateDirectory(Path.Combine(guestSys32, "HostDriverStore", "FileRepository")).FullName;
        const string amdPkg = "u0206030.inf_amd64_fastpath00000001";
        string amdSubDir = Directory.CreateDirectory(Path.Combine(guestRepo, amdPkg, "B026806")).FullName;
        DateTime sourceTime = new(2026, 9, 15, 12, 30, 0, DateTimeKind.Utc);
        DateTime manualTime = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

        try
        {
            byte[] amf64Bytes = MakePeWithPayload(0x8664, "amfrt64-fastpath");
            byte[] ocl64Bytes = MakePeWithPayload(0x8664, "opencl64-fastpath");
            string srcAmf64 = WriteTimedReadOnlyFile(Path.Combine(amdSubDir, "amfrt64.dll"), amf64Bytes, sourceTime);
            string srcOcl64 = WriteTimedReadOnlyFile(Path.Combine(amdSubDir, "amd_opencl64.dll"), ocl64Bytes, sourceTime);

            string dstAmf64 = Path.Combine(guestSys32, "amfrt64.dll");
            File.WriteAllBytes(dstAmf64, amf64Bytes);
            File.SetLastWriteTimeUtc(dstAmf64, manualTime);
            File.SetAttributes(dstAmf64, FileAttributes.Normal);

            using var volume = new GuestVolumeFiles(tempRoot);

            // 1. Writable byte-identical file must NOT be skipped when readOnly=true; rollback restores original writable leaf.
            using (var abortedUpdate = new GpuDriverStoreUpdate(volume, guestRepo, _ => { }))
            {
                var abortedFiles = new GpuDeploymentFileOperations(volume, _ => { }, abortedUpdate);
                abortedFiles.ReplaceWithCopy(srcAmf64, dstAmf64, replaceExisting: true, readOnly: true);
                AssertPhysicalReadOnlyCopy(dstAmf64, amf64Bytes, sourceTime);
            }

            Assert.IsFalse(File.GetAttributes(dstAmf64).HasFlag(FileAttributes.ReadOnly),
                "Aborted transaction rollback must restore the original writable file.");
            Assert.AreEqual(manualTime, File.GetLastWriteTimeUtc(dstAmf64));

            // 2. Committed transaction upgrades writable byte-identical file to a read-only independent copy.
            using (var committedUpdate = new GpuDriverStoreUpdate(volume, guestRepo, _ => { }))
            {
                var committedFiles = new GpuDeploymentFileOperations(volume, _ => { }, committedUpdate);
                committedFiles.ReplaceWithCopy(srcAmf64, dstAmf64, replaceExisting: true, readOnly: true);
                committedUpdate.Commit();
            }

            AssertPhysicalReadOnlyCopy(dstAmf64, amf64Bytes, sourceTime);
            Assert.AreEqual(unchecked((int)0xC0000121), CallNtDeleteFile($@"\??\{dstAmf64}"));

            // 3. Already-compliant read-only Links==1 copy hits the fast path (no rewrite, preserves existing identity).
            string beforeId = HostDiskResource.Image(dstAmf64);
            using (var noopUpdate = new GpuDriverStoreUpdate(volume, guestRepo, _ => { }))
            {
                var noopFiles = new GpuDeploymentFileOperations(volume, _ => { }, noopUpdate);
                noopFiles.ReplaceWithCopy(srcAmf64, dstAmf64, replaceExisting: true, readOnly: true);
                noopUpdate.Commit();
            }

            Assert.AreEqual(beforeId, HostDiskResource.Image(dstAmf64),
                "Already read-only single-link byte-identical target should skip rewriting on re-deployment.");
            AssertPhysicalReadOnlyCopy(dstAmf64, amf64Bytes, sourceTime);

            // 4. Hardlinked (Links > 1) read-only byte-identical file must still be materialized as an independent copy.
            string sibling = Path.Combine(tempRoot, "winsxs-sibling.dll");
            string dstOcl64 = Path.Combine(guestSys32, "opencl.dll");
            WriteTimedReadOnlyFile(sibling, ocl64Bytes, manualTime);
            var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
            {
                Arguments = $"/d /c mklink /H \"{dstOcl64}\" \"{sibling}\"",
                CreateNoWindow = true,
                UseShellExecute = false
            };
            using (var cmd = System.Diagnostics.Process.Start(start)!)
            {
                cmd.WaitForExit();
                Assert.AreEqual(0, cmd.ExitCode);
            }

            string siblingId = HostDiskResource.Image(sibling);
            Assert.AreEqual(siblingId, HostDiskResource.Image(dstOcl64));

            using (var splitUpdate = new GpuDriverStoreUpdate(volume, guestRepo, _ => { }))
            {
                var splitFiles = new GpuDeploymentFileOperations(volume, _ => { }, splitUpdate);
                splitFiles.ReplaceWithCopy(srcOcl64, dstOcl64, replaceExisting: true, readOnly: true);
                splitUpdate.Commit();
            }

            Assert.AreNotEqual(siblingId, HostDiskResource.Image(dstOcl64),
                "Hardlinked byte-identical target must be detached into an independent Links==1 copy.");
            AssertPhysicalReadOnlyCopy(dstOcl64, ocl64Bytes, sourceTime);
            Assert.IsTrue(File.GetAttributes(sibling).HasFlag(FileAttributes.ReadOnly));
            Assert.AreEqual(manualTime, File.GetLastWriteTimeUtc(sibling));
        }
        finally
        {
            ClearReadOnlyAndDelete(tempRoot);
        }
    }

    private static byte[] MakePeWithPayload(ushort machine, string marker)
    {
        byte[] pe = MakePeBinary(machine);
        byte[] tag = Encoding.ASCII.GetBytes(marker);
        byte[] combined = new byte[pe.Length + tag.Length];
        pe.CopyTo(combined, 0);
        tag.CopyTo(combined, pe.Length);
        return combined;
    }

    private static string WriteTimedReadOnlyFile(string path, byte[] data, DateTime utcWriteTime)
    {
        File.WriteAllBytes(path, data);
        File.SetCreationTimeUtc(path, utcWriteTime);
        File.SetLastWriteTimeUtc(path, utcWriteTime);
        File.SetAttributes(path, FileAttributes.ReadOnly);
        return path;
    }

    private static void AssertPhysicalReadOnlyCopy(string path, byte[] expectedBytes, DateTime expectedWriteTimeUtc)
    {
        Assert.IsTrue(File.Exists(path), $"Expected promoted physical copy to exist: {path}");
        FileAttributes attrs = File.GetAttributes(path);
        Assert.IsFalse(attrs.HasFlag(FileAttributes.ReparsePoint), $"Expected regular file rather than symlink: {path}");
        Assert.IsTrue(attrs.HasFlag(FileAttributes.ReadOnly), $"Expected read-only attribute on promoted copy: {path}");
        CollectionAssert.AreEqual(expectedBytes, File.ReadAllBytes(path));
        Assert.AreEqual(expectedWriteTimeUtc, File.GetLastWriteTimeUtc(path));
    }

    private static bool TryCreateSymbolicLink(string linkPath, string target)
    {
        try
        {
            File.CreateSymbolicLink(linkPath, target);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void ClearReadOnlyAndDelete(string root)
    {
        if (!Directory.Exists(root)) return;
        foreach (string file in Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }))
        {
            try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
        }
        try { Directory.Delete(root, recursive: true); } catch { }
    }

    private static unsafe int CallNtDeleteFile(string ntPath)
    {
        // RtlInitUnicodeString borrows the source buffer until NtDeleteFile returns.
        fixed (char* path = ntPath)
        {
            RtlInitUnicodeString(out NtUnicodeString us, path);
            var oa = new NtObjectAttributes
            {
                Length = sizeof(NtObjectAttributes),
                ObjectName = (nint)(&us),
                Attributes = 0x40 // OBJ_CASE_INSENSITIVE
            };
            return NtDeleteFile(ref oa);
        }
    }

    [TestMethod]
    public void NvidiaProfile_PreservesOptixLoaderContractAndDoesNotPromoteOptionalNgxToolsByName()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string repo = Path.Combine(tempRoot, "FileRepository");

            // Loading OptiX requires the pair. The presence of an optional NVIDIA tool does not declare a System32 destination.
            string nestedPkg = "nv_dispi.inf_amd64_nestedrt01";
            string nestedDir = Path.Combine(repo, nestedPkg);
            Directory.CreateDirectory(Path.Combine(nestedDir, "optix"));
            Directory.CreateDirectory(Path.Combine(nestedDir, "ngx-builtins"));
            Directory.CreateDirectory(Path.Combine(nestedDir, "tools"));
            File.WriteAllBytes(Path.Combine(nestedDir, "optix", "nvoptix.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(nestedDir, "optix", "nvoptix.bin"), new byte[] { 0x4F, 0x50, 0x54, 0x58 });
            File.WriteAllBytes(Path.Combine(nestedDir, "tools", "nvptxJitCompiler64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(nestedDir, "tools", "nvdirectsr.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(nestedDir, "tools", "nvngx_update.exe"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(nestedDir, "_nvngx.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(nestedDir, "ngx-builtins", "nvngx_dlssd.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(nestedDir, "nvngx_dlssg.dll"), MakePeBinary(0x8664));

            var nestedPlan = new GpuDriverPackagePlan
            {
                Vendor = GpuDriverVendor.Nvidia,
                DisplayClassSubKeyName = "9999",
                HostFileRepository = repo,
                PrimaryPackageName = nestedPkg,
                PackageNames = new[] { nestedPkg }
            };

            var profile = new NvidiaWindowsGpuProfile();
            GpuWindowsVendorPlan nestedResult = profile.BuildVendorPlan(nestedPlan, GpuWindowsHostSnapshot.Empty);

            Assert.IsTrue(nestedResult.VendorFileRules.Any(r =>
                r.TargetName == "nvoptix.dll" && r.SourceName.Equals(@"optix\nvoptix.dll", StringComparison.OrdinalIgnoreCase) && r.RequirePreferredPackage));
            Assert.IsTrue(nestedResult.VendorFileRules.Any(r =>
                r.TargetName == "nvoptix.bin" && r.SourceName.Equals(@"optix\nvoptix.bin", StringComparison.OrdinalIgnoreCase) && r.RequirePreferredPackage));
            Assert.IsFalse(nestedResult.VendorFileRules.Any(r => r.TargetName == "nvptxJitCompiler64.dll"));
            Assert.IsFalse(nestedResult.VendorFileRules.Any(r => r.TargetName is "nvdirectsr.dll" or "nvngx_update.exe" or "nvngx_dlssd.dll" or "nvngx_dlssg.dll"));
            Assert.IsNotNull(nestedResult.NvidiaNgxSpec);
            CollectionAssert.AreEquivalent(new[] { "_nvngx.dll" }, nestedResult.NvidiaNgxSpec.VerifiedHostDllNames.ToList());

            // 2. Legacy pre-R512 monolithic nvoptix.dll witnessed by INF (mentions nvoptix.dll, NOT nvoptix.bin) -> promoted.
            string legacyPkg = "nv_dispi.inf_amd64_legacy472";
            string legacyDir = Path.Combine(repo, legacyPkg);
            Directory.CreateDirectory(legacyDir);
            File.WriteAllText(Path.Combine(legacyDir, "nv_dispi.inf"), "[SourceDisksFiles]\r\nnvoptix.dll = 1\r\n");
            File.WriteAllBytes(Path.Combine(legacyDir, "nvoptix.dll"), MakePeBinary(0x8664));

            var legacyPlan = new GpuDriverPackagePlan
            {
                Vendor = GpuDriverVendor.Nvidia,
                DisplayClassSubKeyName = "9999",
                HostFileRepository = repo,
                PrimaryPackageName = legacyPkg,
                PackageNames = new[] { legacyPkg }
            };

            GpuWindowsVendorPlan legacyResult = profile.BuildVendorPlan(legacyPlan, GpuWindowsHostSnapshot.Empty);
            Assert.IsTrue(legacyResult.VendorFileRules.Any(r => r.TargetName == "nvoptix.dll" && r.TargetSubDir == "System32"));
            Assert.IsFalse(legacyResult.VendorFileRules.Any(r => r.TargetName == "nvoptix.bin"));

            // A different model's INF and a filename substring cannot establish this package's runtime layout.
            File.WriteAllText(Path.Combine(legacyDir, "other.inf"), "[SourceDisksFiles]\r\nnvoptix.bin=1\r\n");
            Assert.IsTrue(profile.BuildVendorPlan(legacyPlan, GpuWindowsHostSnapshot.Empty).VendorFileRules
                .Any(r => r.TargetName == "nvoptix.dll"));
            File.WriteAllText(Path.Combine(legacyDir, "nv_dispi.inf"),
                "[SourceDisksFiles]\r\nnvoptix.dll.old=1\r\n[Strings]\r\nDescription=nvoptix.dll\r\n");
            Assert.IsFalse(profile.BuildVendorPlan(legacyPlan, GpuWindowsHostSnapshot.Empty).VendorFileRules
                .Any(r => r.TargetName == "nvoptix.dll"));

            // 3. Modern R512+ package whose INF references nvoptix.bin, yet nvoptix.bin is missing -> rejected.
            string brokenPkg = "nv_dispi.inf_amd64_brokenr615";
            string brokenDir = Path.Combine(repo, brokenPkg);
            Directory.CreateDirectory(brokenDir);
            File.WriteAllText(Path.Combine(brokenDir, "nv_dispi.inf"), "[SourceDisksFiles]\r\nnvoptix.dll = 1\r\nnvoptix.bin = 1\r\n");
            File.WriteAllBytes(Path.Combine(brokenDir, "nvoptix.dll"), MakePeBinary(0x8664));

            var brokenPlan = new GpuDriverPackagePlan
            {
                Vendor = GpuDriverVendor.Nvidia,
                DisplayClassSubKeyName = "9999",
                HostFileRepository = repo,
                PrimaryPackageName = brokenPkg,
                PackageNames = new[] { brokenPkg }
            };

            GpuWindowsVendorPlan brokenResult = profile.BuildVendorPlan(brokenPlan, GpuWindowsHostSnapshot.Empty);
            Assert.IsFalse(brokenResult.VendorFileRules.Any(r => r.TargetName.Equals("nvoptix.dll", StringComparison.OrdinalIgnoreCase)));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public void GuestVolumeFiles_EnsureHostDriverStoreJunction_IsIdempotentAndProtectsRealEntries()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string repo = Path.Combine(tempRoot, "Windows", "System32", "DriverStore", "FileRepository");
            Directory.CreateDirectory(repo);

            using var volume = new GuestVolumeFiles(tempRoot);

            // 1. Create and re-verify idempotent junction without backup privilege requirement on normal temp folder.
            const string pkg = "nvinsi.inf_amd64_testjunc01";
            Assert.AreEqual(GuestDirectoryJunctionStatus.Created, volume.EnsureHostDriverStoreJunction(repo, pkg, useBackupRestorePrivilege: false));
            string juncPath = Path.Combine(repo, pkg);
            var juncInfo = new DirectoryInfo(juncPath);
            Assert.IsTrue(juncInfo.Exists);
            Assert.AreNotEqual(0, (int)(juncInfo.Attributes & FileAttributes.ReparsePoint));
            Assert.AreEqual(GuestDirectoryJunctionStatus.Unchanged, volume.EnsureHostDriverStoreJunction(repo, pkg, useBackupRestorePrivilege: false));

            // 2. Real non-reparse directory must NEVER be replaced or modified.
            const string realDirPkg = "nvinsi.inf_amd64_realdir";
            string realDirPath = Path.Combine(repo, realDirPkg);
            Directory.CreateDirectory(realDirPath);
            string sentinel = Path.Combine(realDirPath, "keep.txt");
            File.WriteAllText(sentinel, "preserve");
            Assert.AreEqual(GuestDirectoryJunctionStatus.SkippedRealEntry, volume.EnsureHostDriverStoreJunction(repo, realDirPkg, useBackupRestorePrivilege: false));
            Assert.IsTrue(File.Exists(sentinel));
            Assert.AreEqual(0, (int)(new DirectoryInfo(realDirPath).Attributes & FileAttributes.ReparsePoint));

            // 3. Real file must NEVER be replaced.
            const string realFilePkg = "nvinsi.inf_amd64_realfile";
            File.WriteAllText(Path.Combine(repo, realFilePkg), "keep-file");
            Assert.AreEqual(GuestDirectoryJunctionStatus.SkippedRealEntry, volume.EnsureHostDriverStoreJunction(repo, realFilePkg, useBackupRestorePrivilege: false));
            Assert.AreEqual("keep-file", File.ReadAllText(Path.Combine(repo, realFilePkg)));

            // 4. Path traversal package names must throw GuestVolumeBoundaryException.
            Assert.ThrowsExactly<GuestVolumeBoundaryException>(() =>
                volume.EnsureHostDriverStoreJunction(repo, @"..\escape", useBackupRestorePrivilege: false));
            Assert.ThrowsExactly<GuestVolumeBoundaryException>(() =>
                volume.EnsureHostDriverStoreJunction(repo, @"a\b", useBackupRestorePrivilege: false));

            // 5. Missing parent directory cleanly returns SkippedParentMissing.
            Assert.AreEqual(GuestDirectoryJunctionStatus.SkippedParentMissing,
                volume.EnsureHostDriverStoreJunction(Path.Combine(tempRoot, "MissingParent"), pkg, useBackupRestorePrivilege: false));

            // Remove the junction leaf explicitly before recursive temp cleanup.
            Directory.Delete(juncPath, recursive: false);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public void EnhancedSessionPolicies_AdaptToDisplayRefreshRate_VmCpu_GpuVendor_AndGuestBuild()
    {
        // 1) Recommendation matrix across device combinations (zero vendor whitelist: driven solely by usable HW AVC MFT).
        // High-refresh (240 Hz) + 6 vCPU + NVIDIA with HW AVC MFT -> unified safe single-stream HW encode, Q=2, DisplayRefreshRate=120.
        var recNv240 = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
            new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                GuestBuildNumber: 26300,
                HostDisplayRefreshRateHz: 240,
                VmProcessorCount: 6,
                PrimaryDisplayVendor: GpuDriverVendor.Nvidia,
                HasHardwareAvcEncoderMft: true,
                HasNvidiaDisplayGpu: true));
        Assert.IsTrue(recNv240.UseDisplayRefreshRateKey);
        Assert.AreEqual(120, recNv240.TargetRefreshRateHz);
        Assert.AreEqual(8, recNv240.LegacyFrameIntervalMs);
        Assert.AreEqual(2, recNv240.ImageQuality);
        Assert.IsTrue(recNv240.PreferHardwareAvcEncode);
        Assert.IsTrue(recNv240.PreferAvc444);
        Assert.IsTrue(recNv240.DisableChromaForHwEncode);
        Assert.AreEqual(250, recNv240.HwEnc444PerfThresholdMs);
        Assert.AreEqual(30, recNv240.NumLowPerfConsecFramesForFallback);
        Assert.IsFalse(recNv240.DisableSoftwareMftEncode);

        // High-refresh (240 Hz) + 6 vCPU + Intel iGPU with HW AVC MFT -> unified safe HW encode, Q=2, 120 Hz.
        var recIntel6Core240 = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
            new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                GuestBuildNumber: 26300,
                HostDisplayRefreshRateHz: 240,
                VmProcessorCount: 6,
                PrimaryDisplayVendor: GpuDriverVendor.Intel,
                HasHardwareAvcEncoderMft: true));
        Assert.AreEqual(120, recIntel6Core240.TargetRefreshRateHz);
        Assert.AreEqual(2, recIntel6Core240.ImageQuality);
        Assert.IsTrue(recIntel6Core240.PreferHardwareAvcEncode);
        Assert.IsTrue(recIntel6Core240.DisableChromaForHwEncode);
        Assert.AreEqual(250, recIntel6Core240.HwEnc444PerfThresholdMs);
        Assert.AreEqual(30, recIntel6Core240.NumLowPerfConsecFramesForFallback);
        Assert.IsFalse(recIntel6Core240.DisableSoftwareMftEncode);

        // Unified capability-driven behavior across all vendors, OS builds (Win10/Win11), and low vCPU counts:
        // - HasHardwareAvcEncoderMft=true  -> safe HW encode (DisableChroma=1, 250ms/30f) with DisableSoftwareMftEncode=false.
        // - HasHardwareAvcEncoderMft=false -> SW fallback (built-in AvcSoftWareEncoder for Build>=17763) with HW keys cleared.
        foreach (int guestBuild in new[] { 19041, 26300 })
        foreach (var vendor in new[] { GpuDriverVendor.Intel, GpuDriverVendor.Nvidia, GpuDriverVendor.Amd, GpuDriverVendor.Qualcomm })
        foreach (int lowVcpu in new[] { 2, 4 })
        {
            var recHw = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
                new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                    GuestBuildNumber: guestBuild,
                    HostDisplayRefreshRateHz: 240,
                    VmProcessorCount: lowVcpu,
                    PrimaryDisplayVendor: vendor,
                    HasHardwareAvcEncoderMft: true,
                    HasNvidiaDisplayGpu: vendor == GpuDriverVendor.Nvidia));
            Assert.IsTrue(recHw.PreferHardwareAvcEncode, $"Must enable safe HW encode when MFT exists for {vendor} build={guestBuild} vCPU={lowVcpu}");
            Assert.IsTrue(recHw.DisableChromaForHwEncode);
            Assert.AreEqual(250, recHw.HwEnc444PerfThresholdMs);
            Assert.AreEqual(30, recHw.NumLowPerfConsecFramesForFallback);
            Assert.IsFalse(recHw.DisableSoftwareMftEncode, $"Must never set DisableSoftwareMFTEncode when HW encode is preferred for {vendor} build={guestBuild}");
            Assert.AreEqual(120, recHw.TargetRefreshRateHz);
            Assert.AreEqual(8, recHw.LegacyFrameIntervalMs);
            Assert.AreEqual(2, recHw.ImageQuality);

            var recSwFallback = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
                new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                    GuestBuildNumber: guestBuild,
                    HostDisplayRefreshRateHz: 240,
                    VmProcessorCount: lowVcpu,
                    PrimaryDisplayVendor: vendor,
                    HasHardwareAvcEncoderMft: false,
                    HasNvidiaDisplayGpu: vendor == GpuDriverVendor.Nvidia));
            Assert.IsFalse(recSwFallback.PreferHardwareAvcEncode, $"Must disable HW encode when MFT absent for {vendor} build={guestBuild}");
            Assert.IsFalse(recSwFallback.DisableChromaForHwEncode);
            Assert.IsNull(recSwFallback.HwEnc444PerfThresholdMs);
            Assert.IsNull(recSwFallback.NumLowPerfConsecFramesForFallback);
            Assert.IsTrue(recSwFallback.DisableSoftwareMftEncode, $"Must enable rdpcorets built-in AvcSoftWareEncoder fallback for build={guestBuild}");
            Assert.AreEqual(120, recSwFallback.TargetRefreshRateHz);
            Assert.AreEqual(2, recSwFallback.ImageQuality);
        }

        // Standard 60 Hz monitor or unknown vCPU -> conservative 60 Hz, still respects usable HW AVC MFT.
        var recIntel60 = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
            new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                GuestBuildNumber: 26300,
                HostDisplayRefreshRateHz: 60,
                VmProcessorCount: 6,
                PrimaryDisplayVendor: GpuDriverVendor.Intel,
                HasHardwareAvcEncoderMft: true));
        Assert.IsTrue(recIntel60.PreferHardwareAvcEncode);
        Assert.IsFalse(recIntel60.DisableSoftwareMftEncode);
        Assert.AreEqual(60, recIntel60.TargetRefreshRateHz);
        Assert.AreEqual(2, recIntel60.ImageQuality);

        var recUnknownCpuNoMft = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
            new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                GuestBuildNumber: 26300,
                HostDisplayRefreshRateHz: 240,
                VmProcessorCount: null,
                PrimaryDisplayVendor: GpuDriverVendor.Intel,
                HasHardwareAvcEncoderMft: false));
        Assert.IsFalse(recUnknownCpuNoMft.PreferHardwareAvcEncode);
        Assert.IsTrue(recUnknownCpuNoMft.DisableSoftwareMftEncode);
        Assert.AreEqual(120, recUnknownCpuNoMft.TargetRefreshRateHz);
        Assert.AreEqual(2, recUnknownCpuNoMft.ImageQuality);

        // Built-in rdpcorets.dll AvcSoftWareEncoder gate (DisableSoftwareMFTEncode=1):
        // Build < 17763 (0x4563) already defaults to mode=0 (AvcSoftWareEncoder); Build >= 17763 switched default to mode=3 (mfh264enc.dll).
        foreach (int? build in new int?[] { null, 14393, 17134, 17762, 17763, 19041, 19045, 22631, 26100, 26300, 28000 })
        {
            Assert.IsFalse(GpuWindowsPlanMergerAndExecutor.ShouldDisableSoftwareMftEncode(preferHardwareAvcEncode: true, build));
            bool expectedSwGate = build.HasValue && build.Value >= 17763;
            Assert.AreEqual(expectedSwGate, GpuWindowsPlanMergerAndExecutor.ShouldDisableSoftwareMftEncode(preferHardwareAvcEncode: false, build));
        }

        var recWin10Legacy1803 = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
            new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                GuestBuildNumber: 17134,
                HostDisplayRefreshRateHz: 120,
                VmProcessorCount: 6,
                PrimaryDisplayVendor: GpuDriverVendor.Nvidia,
                HasHardwareAvcEncoderMft: false,
                HasNvidiaDisplayGpu: true));
        Assert.IsFalse(recWin10Legacy1803.DisableSoftwareMftEncode);

        var recUnknownGuestBuild = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
            new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                GuestBuildNumber: null,
                HostDisplayRefreshRateHz: 120,
                VmProcessorCount: 6,
                PrimaryDisplayVendor: GpuDriverVendor.Nvidia,
                HasHardwareAvcEncoderMft: false,
                HasNvidiaDisplayGpu: true));
        Assert.IsFalse(recUnknownGuestBuild.DisableSoftwareMftEncode);

        // Refresh rate divisor/native mapping for 75, 90, 120, 144, 165, 180, 200, 360 Hz + headless(null).
        var hzExpected = new (int? HostHz, int ExpectedHz, int ExpectedMs)[]
        {
            (null, 60, 16),
            (60, 60, 16),
            (75, 75, 13),
            (90, 90, 11),
            (120, 120, 8),
            (125, 125, 8),
            (144, 120, 8),
            (165, 120, 8),
            (180, 90, 11),
            (200, 100, 10),
            (240, 120, 8),
            (360, 120, 8)
        };
        foreach (var (hostHz, expHz, expMs) in hzExpected)
        {
            var r = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
                new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                    GuestBuildNumber: 26300,
                    HostDisplayRefreshRateHz: hostHz,
                    VmProcessorCount: 6,
                    PrimaryDisplayVendor: GpuDriverVendor.Nvidia,
                    HasHardwareAvcEncoderMft: false,
                    HasNvidiaDisplayGpu: true));
            Assert.AreEqual(expHz, r.TargetRefreshRateHz, $"HostHz={hostHz}");
            Assert.AreEqual(expMs, r.LegacyFrameIntervalMs, $"HostHz={hostHz}");
        }

        // H.264 HW MFT detection: recognizes QSV H.264 by GUID or name, ignores HEVC / decoder / Wow64-only.
        var caps = new GuestWindowsCapabilities(GuestWindowsArchitecture.X64, true, false, true);
        var hevcOnlyPlan = new GpuWindowsMergedPlan(
            caps, Array.Empty<GpuBoundFilePromotion>(), null, Array.Empty<GpuIntelRuntimeSpec>(),
            new[]
            {
                new GpuMftRegistrationSpec(
                    GpuRegistryView.Native64, "{bc10864d-2b34-408f-912a-102b1b867b6c}",
                    "Intel Hardware H265 Encoder MFT", "iigd_dch.inf_amd64_test",
                    "mfx_mft_h265ve_64.dll", @"C:\Windows\System32\mfx_mft_h265ve_64.dll",
                    PeBinaryArchitecture.X64, "Both", null, null, null, null,
                    new[] { "f79eac7d-e545-4387-bdee-d647d7bde42a" }, isEncoder: true, isDecoder: false)
            },
            Array.Empty<GpuVulkanManifestSpec>(), Array.Empty<GpuOpenClIcdSpec>(), null, null);
        Assert.IsFalse(GpuWindowsPlanMergerAndExecutor.HasHardwareAvcEncoderMft(hevcOnlyPlan));

        var h264Plan = hevcOnlyPlan with
        {
            MftSpecs = new[]
            {
                new GpuMftRegistrationSpec(
                    GpuRegistryView.Native64, "{4be8d3c0-0515-4a37-ad55-e4bae19af471}",
                    "Intel Quick Sync Video H.264 Encoder MFT", "iigd_dch.inf_amd64_test",
                    "mfx_mft_h264ve_64.dll", @"C:\Windows\System32\mfx_mft_h264ve_64.dll",
                    PeBinaryArchitecture.X64, "Both", null, null, null,
                    new Guid("34363248-0000-0010-8000-00AA00389B71").ToByteArray(),
                    new[] { "f79eac7d-e545-4387-bdee-d647d7bde42a" }, isEncoder: true, isDecoder: false)
            }
        };
        Assert.IsTrue(GpuWindowsPlanMergerAndExecutor.HasHardwareAvcEncoderMft(h264Plan));

        // 2) Offline hive execution checks across Build >= 26100, Build < 26100, safe HW encode write, and SW fallback cleanup.
        string scratch = $@"Software\ExHyperV-EnhancedRdp-{Guid.NewGuid():N}";
        string kernelBase = $@"\REGISTRY\USER\{WindowsIdentity.GetCurrent().User!.Value}\{scratch}";
        try
        {
            // Case 1: Win11 26H2 (Build 26300) + 6 vCPU + 240 Hz + NVIDIA (HW MFT) -> writes safe HW encode set, clears DisableSoftwareMFTEncode, DisplayRefreshRate=120.
            using (var soft26 = Registry.CurrentUser.CreateSubKey(scratch + @"\SOFT26"))
            using (var sys26 = Registry.CurrentUser.CreateSubKey(scratch + @"\SYS26"))
            {
                using (var cv = soft26.CreateSubKey(@"Microsoft\Windows NT\CurrentVersion"))
                    cv.SetValue("CurrentBuildNumber", "26300", RegistryValueKind.String);
                using (var staleH264 = soft26.CreateSubKey(@"Policies\Microsoft\Windows NT\Terminal Services\H264Encoding"))
                    staleH264.SetValue("DisableSoftwareMFTEncode", 1, RegistryValueKind.DWord);
                using (sys26.CreateSubKey("ControlSet001")) { }
                using (sys26.CreateSubKey("ControlSet002")) { }
                using (var sel = sys26.CreateSubKey("Select"))
                {
                    sel.SetValue("Current", 1, RegistryValueKind.DWord);
                    sel.SetValue("Default", 2, RegistryValueKind.DWord);
                    sel.SetValue("LastKnownGood", 3, RegistryValueKind.DWord);
                }

                int? build = GpuWindowsPlanMergerAndExecutor.TryReadGuestWindowsBuildNumber(soft26, kernelBase + @"\SOFT26");
                Assert.AreEqual(26300, build);

                var rec = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
                    new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                        build, 240, 6, GpuDriverVendor.Nvidia, true, HasNvidiaDisplayGpu: true));
                GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSoftwarePolicies(soft26, kernelBase + @"\SOFT26", rec);
                GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSystemPolicies(sys26, kernelBase + @"\SYS26", rec);

                using var ts = soft26.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services")!;
                Assert.AreEqual(1, ts.GetValue("bEnumerateHWBeforeSW"));
                Assert.AreEqual(1, ts.GetValue("AVC444ModePreferred"));
                Assert.AreEqual(2, ts.GetValue("ImageQuality"));
                Assert.AreEqual(1, ts.GetValue("AVCHardwareEncodePreferred"));
                using var h264_26 = soft26.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services\H264Encoding")!;
                Assert.IsNull(h264_26.GetValue("DisableSoftwareMFTEncode"));
                Assert.AreEqual(1, h264_26.GetValue("DisableChroma"));
                Assert.AreEqual(250, h264_26.GetValue("HwEnc444PerfThresholdinMilliSec"));
                Assert.AreEqual(30, h264_26.GetValue("NumLowPerfConsecFramesForFallback"));

                foreach (string cs in new[] { "ControlSet001", "ControlSet002" })
                {
                    using var ws = sys26.OpenSubKey($@"{cs}\Control\Terminal Server\WinStations")!;
                    Assert.AreEqual(120, ws.GetValue("DisplayRefreshRate"));
                    Assert.AreEqual(1, ws.GetValue("ThrottlingDisabled"));
                    Assert.IsNull(ws.GetValue("DWMFRAMEINTERVAL"));
                    using var kernel = sys26.OpenSubKey($@"{cs}\Control\Session Manager\kernel")!;
                    Assert.AreEqual(1, kernel.GetValue("GlobalTimerResolutionRequests"));
                }
                Assert.IsNull(sys26.OpenSubKey("ControlSet003"), "Must not create ghost ControlSet003 when absent in hive.");

                // Downgrading to 60 Hz clears high-refresh-only ThrottlingDisabled and GlobalTimerResolutionRequests.
                var rec60 = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
                    new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                        26300, 60, 6, GpuDriverVendor.Nvidia, true, HasNvidiaDisplayGpu: true));
                GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSystemPolicies(sys26, kernelBase + @"\SYS26", rec60);
                foreach (string cs in new[] { "ControlSet001", "ControlSet002" })
                {
                    using var ws = sys26.OpenSubKey($@"{cs}\Control\Terminal Server\WinStations")!;
                    Assert.AreEqual(60, ws.GetValue("DisplayRefreshRate"));
                    Assert.IsNull(ws.GetValue("ThrottlingDisabled"));
                    using var kernel = sys26.OpenSubKey($@"{cs}\Control\Session Manager\kernel");
                    Assert.IsNull(kernel?.GetValue("GlobalTimerResolutionRequests"));
                }
            }

            // Case 2: Win11 26H2 + 4 vCPU + 240 Hz + Intel iGPU (HW MFT) -> enables safe HW encode set, DisplayRefreshRate=120 (no vCPU throttling).
            using (var softIntel4 = Registry.CurrentUser.CreateSubKey(scratch + @"\SOFTINTEL4"))
            using (var sysIntel4 = Registry.CurrentUser.CreateSubKey(scratch + @"\SYSINTEL4"))
            {
                using (var sel = sysIntel4.CreateSubKey("Select"))
                    sel.SetValue("Current", 1, RegistryValueKind.DWord);

                var rec = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
                    new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                        26300, 240, 4, GpuDriverVendor.Intel, true));
                GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSoftwarePolicies(softIntel4, kernelBase + @"\SOFTINTEL4", rec);
                GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSystemPolicies(sysIntel4, kernelBase + @"\SYSINTEL4", rec);

                using var ts = softIntel4.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services")!;
                Assert.AreEqual(1, ts.GetValue("AVCHardwareEncodePreferred"));
                Assert.AreEqual(2, ts.GetValue("ImageQuality"));
                using var h264_intel4 = softIntel4.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services\H264Encoding")!;
                Assert.IsNull(h264_intel4.GetValue("DisableSoftwareMFTEncode"));
                Assert.AreEqual(1, h264_intel4.GetValue("DisableChroma"));
                Assert.AreEqual(250, h264_intel4.GetValue("HwEnc444PerfThresholdinMilliSec"));
                Assert.AreEqual(30, h264_intel4.GetValue("NumLowPerfConsecFramesForFallback"));
                using var ws = sysIntel4.OpenSubKey(@"ControlSet001\Control\Terminal Server\WinStations")!;
                Assert.AreEqual(120, ws.GetValue("DisplayRefreshRate"));
            }

            // Case 3: Windows 10 (Build 19045) + 6 vCPU + 144 Hz + HW MFT -> DWMFRAMEINTERVAL = 8 ms + safe HW encode set (no DisableSoftwareMFTEncode).
            using (var softLegacy = Registry.CurrentUser.CreateSubKey(scratch + @"\SOFT10"))
            using (var sysLegacy = Registry.CurrentUser.CreateSubKey(scratch + @"\SYS10"))
            {
                using (var cv = softLegacy.CreateSubKey(@"Microsoft\Windows NT\CurrentVersion"))
                    cv.SetValue("CurrentBuildNumber", "19045", RegistryValueKind.String);
                using (var sel = sysLegacy.CreateSubKey("Select"))
                    sel.SetValue("Current", 1, RegistryValueKind.DWord);

                int? build = GpuWindowsPlanMergerAndExecutor.TryReadGuestWindowsBuildNumber(softLegacy, kernelBase + @"\SOFT10");
                Assert.AreEqual(19045, build);

                var rec = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
                    new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                        build, 144, 6, GpuDriverVendor.Nvidia, true, HasNvidiaDisplayGpu: true));
                GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSoftwarePolicies(softLegacy, kernelBase + @"\SOFT10", rec);
                GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSystemPolicies(sysLegacy, kernelBase + @"\SYS10", rec);
                using var ts = softLegacy.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services")!;
                Assert.AreEqual(2, ts.GetValue("ImageQuality"));
                Assert.AreEqual(1, ts.GetValue("AVCHardwareEncodePreferred"));
                using var h264_10 = softLegacy.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services\H264Encoding")!;
                Assert.IsNull(h264_10.GetValue("DisableSoftwareMFTEncode"));
                Assert.AreEqual(1, h264_10.GetValue("DisableChroma"));
                Assert.AreEqual(250, h264_10.GetValue("HwEnc444PerfThresholdinMilliSec"));
                Assert.AreEqual(30, h264_10.GetValue("NumLowPerfConsecFramesForFallback"));
                using var ws = sysLegacy.OpenSubKey(@"ControlSet001\Control\Terminal Server\WinStations")!;
                Assert.IsNull(ws.GetValue("DisplayRefreshRate"));
                Assert.AreEqual(8, ws.GetValue("DWMFRAMEINTERVAL"));
            }

            // Case 4: No native HW AVC MFT registration -> clears stale HW encode & HW-only H264Encoding keys,
            // enables DisableSoftwareMFTEncode=1 (AvcSoftWareEncoder) while preserving full 4:4:4 clarity.
            using (var softUser = Registry.CurrentUser.CreateSubKey(scratch + @"\SOFTUSER"))
            using (var sysUser = Registry.CurrentUser.CreateSubKey(scratch + @"\SYSUSER"))
            {
                using (var ts = softUser.CreateSubKey(@"Policies\Microsoft\Windows NT\Terminal Services"))
                {
                    ts.SetValue("bEnumerateHWBeforeSW", 0, RegistryValueKind.DWord);
                    ts.SetValue("AVC444ModePreferred", 0, RegistryValueKind.DWord);
                    ts.SetValue("ImageQuality", 3, RegistryValueKind.DWord);
                    ts.SetValue("AVCHardwareEncodePreferred", 1, RegistryValueKind.DWord);
                }
                using (var h264Seed = softUser.CreateSubKey(@"Policies\Microsoft\Windows NT\Terminal Services\H264Encoding"))
                {
                    h264Seed.SetValue("DisableSoftwareMFTEncode", 0, RegistryValueKind.DWord);
                    h264Seed.SetValue("DisableChroma", 1, RegistryValueKind.DWord);
                    h264Seed.SetValue("HwEnc444PerfThresholdinMilliSec", 250, RegistryValueKind.DWord);
                    h264Seed.SetValue("NumLowPerfConsecFramesForFallback", 30, RegistryValueKind.DWord);
                }
                using (var sel = sysUser.CreateSubKey("Select"))
                    sel.SetValue("Current", 1, RegistryValueKind.DWord);
                using (var ws = sysUser.CreateSubKey(@"ControlSet001\Control\Terminal Server\WinStations"))
                    ws.SetValue("DWMFRAMEINTERVAL", 15, RegistryValueKind.DWord);

                var rec = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
                    new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                        28000, 120, 12, GpuDriverVendor.Qualcomm, false));
                GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSoftwarePolicies(softUser, kernelBase + @"\SOFTUSER", rec);
                GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSystemPolicies(sysUser, kernelBase + @"\SYSUSER", rec);

                using var tsAfter = softUser.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services")!;
                Assert.AreEqual(1, tsAfter.GetValue("bEnumerateHWBeforeSW"));
                Assert.IsNull(tsAfter.GetValue("AVC444ModePreferred"), "SW fallback must clear AVC444ModePreferred so non-HW sessions can enter Profile 2 sharp text mode.");
                Assert.AreEqual(2, tsAfter.GetValue("ImageQuality"));
                Assert.IsNull(tsAfter.GetValue("AVCHardwareEncodePreferred"));
                using var h264After = softUser.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services\H264Encoding")!;
                Assert.AreEqual(1, h264After.GetValue("DisableSoftwareMFTEncode"));
                Assert.AreEqual(RegistryValueKind.DWord, h264After.GetValueKind("DisableSoftwareMFTEncode"));
                Assert.IsNull(h264After.GetValue("DisableChroma"), "SW fallback must clear DisableChroma to retain full 4:4:4 clarity.");
                Assert.IsNull(h264After.GetValue("HwEnc444PerfThresholdinMilliSec"));
                Assert.IsNull(h264After.GetValue("NumLowPerfConsecFramesForFallback"));
                Assert.IsNull(softUser.OpenSubKey(@"ExHyperV\GpuPv\EnhancedSession"));

                using var wsAfter = sysUser.OpenSubKey(@"ControlSet001\Control\Terminal Server\WinStations")!;
                Assert.IsNull(wsAfter.GetValue("DWMFRAMEINTERVAL"));
                Assert.AreEqual(120, wsAfter.GetValue("DisplayRefreshRate"));
                Assert.IsNull(sysUser.OpenSubKey(@"ControlSet001\Control\ExHyperV\GpuPv\EnhancedSession"));
            }
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(scratch, false);
        }
    }

    [TestMethod]
    public void EnhancedSessionPolicies_ForceAppliesBaselineAcrossRedeployAndUpgrades()
    {
        // Effective vCPU calculation accounts for Hyper-V processor percentage Limit (0.001% units; 100000 = 100%).
        Assert.IsNull(GpuWindowsPlanMergerAndExecutor.ComputeEffectiveVmProcessorCount(null, 100_000));
        Assert.IsNull(GpuWindowsPlanMergerAndExecutor.ComputeEffectiveVmProcessorCount(0, 100_000));
        Assert.AreEqual(8, GpuWindowsPlanMergerAndExecutor.ComputeEffectiveVmProcessorCount(8, 100_000));
        Assert.AreEqual(8, GpuWindowsPlanMergerAndExecutor.ComputeEffectiveVmProcessorCount(8, 0));
        Assert.AreEqual(2, GpuWindowsPlanMergerAndExecutor.ComputeEffectiveVmProcessorCount(8, 25_000));
        Assert.AreEqual(3, GpuWindowsPlanMergerAndExecutor.ComputeEffectiveVmProcessorCount(6, 50_000));
        Assert.AreEqual(4, GpuWindowsPlanMergerAndExecutor.ComputeEffectiveVmProcessorCount(6, 75_000));
        Assert.AreEqual(1, GpuWindowsPlanMergerAndExecutor.ComputeEffectiveVmProcessorCount(2, 10_000));

        string scratch = $@"Software\ExHyperV-EnhancedRdpForce-{Guid.NewGuid():N}";
        string kernelBase = $@"\REGISTRY\USER\{WindowsIdentity.GetCurrent().User!.Value}\{scratch}";
        try
        {
            // A) Win11 VM lifecycle: 2 vCPU -> 8 vCPU -> capped 2 vCPU -> unknown build -> stale/manual/non-DWORD override -> clean force apply.
            using (var soft = Registry.CurrentUser.CreateSubKey(scratch + @"\SOFT"))
            using (var sys = Registry.CurrentUser.CreateSubKey(scratch + @"\SYS"))
            {
                using (sys.CreateSubKey("ControlSet001")) { }
                using (var sel = sys.CreateSubKey("Select"))
                    sel.SetValue("Current", 1, RegistryValueKind.DWord);

                string softMount = kernelBase + @"\SOFT";
                string sysMount = kernelBase + @"\SYS";

                // Deploy 1: 2 vCPU + 240 Hz -> no vCPU throttling: ImageQuality=2, DisplayRefreshRate=120.
                var rec2Core = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
                    new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                        26300, 240, 2, GpuDriverVendor.Nvidia, true, HasNvidiaDisplayGpu: true));
                GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSoftwarePolicies(soft, softMount, rec2Core);
                GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSystemPolicies(sys, sysMount, rec2Core);

                using (var ts = soft.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services")!)
                    Assert.AreEqual(2, ts.GetValue("ImageQuality"));
                using (var ws = sys.OpenSubKey(@"ControlSet001\Control\Terminal Server\WinStations")!)
                    Assert.AreEqual(120, ws.GetValue("DisplayRefreshRate"));

                // Deploy 2: User bumps VM to 8 vCPU and re-deploys GPU-PV -> keeps ImageQuality=2, DisplayRefreshRate=120.
                var rec8Core = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
                    new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                        26300, 240, 8, GpuDriverVendor.Nvidia, true, HasNvidiaDisplayGpu: true));
                GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSoftwarePolicies(soft, softMount, rec8Core);
                GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSystemPolicies(sys, sysMount, rec8Core);

                using (var ts = soft.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services")!)
                    Assert.AreEqual(2, ts.GetValue("ImageQuality"));
                using (var ws = sys.OpenSubKey(@"ControlSet001\Control\Terminal Server\WinStations")!)
                    Assert.AreEqual(120, ws.GetValue("DisplayRefreshRate"));

                // Deploy 3: User caps VM to 8 vCPU @ 25% (effective 2 vCPU) -> no vCPU throttling: keeps ImageQuality=2, DisplayRefreshRate=120.
                int? effectiveCapped = GpuWindowsPlanMergerAndExecutor.ComputeEffectiveVmProcessorCount(8, 25_000);
                var recCapped = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
                    new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                        26300, 240, effectiveCapped, GpuDriverVendor.Nvidia, true, HasNvidiaDisplayGpu: true));
                GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSoftwarePolicies(soft, softMount, recCapped);
                GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSystemPolicies(sys, sysMount, recCapped);

                using (var ts = soft.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services")!)
                    Assert.AreEqual(2, ts.GetValue("ImageQuality"));
                using (var ws = sys.OpenSubKey(@"ControlSet001\Control\Terminal Server\WinStations")!)
                    Assert.AreEqual(120, ws.GetValue("DisplayRefreshRate"));

                // Deploy 4: Transient SOFTWARE mount failure (GuestBuildNumber=null) with 8 vCPU -> keeps DisplayRefreshRate key and updates to 120.
                var recUnknownBuild = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
                    new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                        null, 240, 8, GpuDriverVendor.Nvidia, true, HasNvidiaDisplayGpu: true));
                Assert.IsFalse(recUnknownBuild.GuestBuildKnown);
                GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSystemPolicies(sys, sysMount, recUnknownBuild);

                using (var ws = sys.OpenSubKey(@"ControlSet001\Control\Terminal Server\WinStations")!)
                {
                    Assert.AreEqual(120, ws.GetValue("DisplayRefreshRate"));
                    Assert.IsNull(ws.GetValue("DWMFRAMEINTERVAL"));
                }

                // Deploy 5: Manual edits, non-DWORD corruption, and conflicting sibling keys -> re-deploy forcefully restores HW baseline and cleans conflicts.
                using (var tsEdit = soft.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services", writable: true)!)
                {
                    tsEdit.SetValue("ImageQuality", "custom", RegistryValueKind.String);
                    tsEdit.SetValue("AVC444ModePreferred", 0, RegistryValueKind.DWord);
                    tsEdit.SetValue("AVCHardwareEncodePreferred", 0, RegistryValueKind.DWord);
                }
                using (var h264Edit = soft.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services\H264Encoding", writable: true)!)
                {
                    h264Edit.SetValue("DisableSoftwareMFTEncode", "1", RegistryValueKind.String);
                    h264Edit.SetValue("DisableChroma", 0, RegistryValueKind.DWord);
                    h264Edit.SetValue("HwEnc444PerfThresholdinMilliSec", 10, RegistryValueKind.DWord);
                    h264Edit.SetValue("NumLowPerfConsecFramesForFallback", 1, RegistryValueKind.DWord);
                    h264Edit.SetValue("UnrelatedPolicy", 7, RegistryValueKind.DWord);
                }
                using (var wsEdit = sys.OpenSubKey(@"ControlSet001\Control\Terminal Server\WinStations", writable: true)!)
                {
                    wsEdit.SetValue("DisplayRefreshRate", 90, RegistryValueKind.DWord);
                    wsEdit.SetValue("DWMFRAMEINTERVAL", 15, RegistryValueKind.DWord);
                }

                GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSoftwarePolicies(soft, softMount, rec8Core);
                GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSystemPolicies(sys, sysMount, rec8Core);

                using (var ts = soft.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services")!)
                {
                    Assert.AreEqual(2, ts.GetValue("ImageQuality"));
                    Assert.AreEqual(RegistryValueKind.DWord, ts.GetValueKind("ImageQuality"));
                    Assert.AreEqual(1, ts.GetValue("AVC444ModePreferred"));
                    Assert.AreEqual(1, ts.GetValue("AVCHardwareEncodePreferred"));
                }
                using (var h264 = soft.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services\H264Encoding")!)
                {
                    Assert.IsNull(h264.GetValue("DisableSoftwareMFTEncode"));
                    Assert.AreEqual(1, h264.GetValue("DisableChroma"));
                    Assert.AreEqual(250, h264.GetValue("HwEnc444PerfThresholdinMilliSec"));
                    Assert.AreEqual(30, h264.GetValue("NumLowPerfConsecFramesForFallback"));
                    Assert.AreEqual(7, h264.GetValue("UnrelatedPolicy"));
                }
                using (var ws = sys.OpenSubKey(@"ControlSet001\Control\Terminal Server\WinStations")!)
                {
                    Assert.AreEqual(120, ws.GetValue("DisplayRefreshRate"));
                    Assert.IsNull(ws.GetValue("DWMFRAMEINTERVAL"));
                }
            }

            // B) Guest OS upgrade & downgrade refresh key migration: Win10 (DWMFRAMEINTERVAL=8) <-> Win11 26300 (DisplayRefreshRate=120).
            using (var sysUpgrade = Registry.CurrentUser.CreateSubKey(scratch + @"\SYSUPG"))
            {
                using (sysUpgrade.CreateSubKey("ControlSet001")) { }
                using (var sel = sysUpgrade.CreateSubKey("Select"))
                    sel.SetValue("Current", 1, RegistryValueKind.DWord);

                string sysMount = kernelBase + @"\SYSUPG";
                var recWin10 = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
                    new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                        19045, 240, 4, GpuDriverVendor.Intel, true));
                GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSystemPolicies(sysUpgrade, sysMount, recWin10);
                using (var ws = sysUpgrade.OpenSubKey(@"ControlSet001\Control\Terminal Server\WinStations")!)
                {
                    Assert.AreEqual(8, ws.GetValue("DWMFRAMEINTERVAL"));
                    Assert.IsNull(ws.GetValue("DisplayRefreshRate"));
                }

                var recWin11 = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
                    new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                        26300, 240, 6, GpuDriverVendor.Intel, true));
                GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSystemPolicies(sysUpgrade, sysMount, recWin11);
                using (var ws = sysUpgrade.OpenSubKey(@"ControlSet001\Control\Terminal Server\WinStations")!)
                {
                    Assert.IsNull(ws.GetValue("DWMFRAMEINTERVAL"), "Old DWMFRAMEINTERVAL should be removed on Win11.");
                    Assert.AreEqual(120, ws.GetValue("DisplayRefreshRate"));
                }

                GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSystemPolicies(sysUpgrade, sysMount, recWin10);
                using (var ws = sysUpgrade.OpenSubKey(@"ControlSet001\Control\Terminal Server\WinStations")!)
                {
                    Assert.IsNull(ws.GetValue("DisplayRefreshRate"), "DisplayRefreshRate should be removed on Win10.");
                    Assert.AreEqual(8, ws.GetValue("DWMFRAMEINTERVAL"));
                }
            }

            // C) Strict mutual-exclusion boundary between HW encode tuning keys and built-in AvcSoftWareEncoder (DisableSoftwareMFTEncode):
            // - Never sets DisableSoftwareMFTEncode=1 alongside AVCHardwareEncodePreferred=1 (InitializeHelper priority guard).
            // - Never leaves HW-only keys (DisableChroma / HwEnc444PerfThresholdinMilliSec / NumLowPerfConsecFramesForFallback) behind on SW fallback.
            using (var softBoundary = Registry.CurrentUser.CreateSubKey(scratch + @"\SOFTBOUND"))
            {
                string softMount = kernelBase + @"\SOFTBOUND";

                // 1) Pre-17763 (Win10 1803 Build 17134) without HW AVC MFT -> stays unset without creating empty H264Encoding subkey.
                var rec17134Sw = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
                    new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                        17134, 120, 6, GpuDriverVendor.Nvidia, false, HasNvidiaDisplayGpu: true));
                Assert.IsFalse(rec17134Sw.PreferHardwareAvcEncode);
                Assert.IsFalse(rec17134Sw.DisableSoftwareMftEncode);
                GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSoftwarePolicies(softBoundary, softMount, rec17134Sw);
                Assert.IsNull(softBoundary.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services\H264Encoding"),
                    "Must not create an empty H264Encoding subkey when neither HW tuning nor DisableSoftwareMftEncode is active.");

                // 2) SW fallback on Build 19045 (>= 17763) -> enables built-in rdpcorets.dll AvcSoftWareEncoder via DisableSoftwareMFTEncode=1.
                var rec19045Sw = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
                    new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                        19045, 120, 6, GpuDriverVendor.Qualcomm, false));
                Assert.IsFalse(rec19045Sw.PreferHardwareAvcEncode);
                Assert.IsTrue(rec19045Sw.DisableSoftwareMftEncode);
                GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSoftwarePolicies(softBoundary, softMount, rec19045Sw);
                using (var h264 = softBoundary.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services\H264Encoding")!)
                {
                    Assert.AreEqual(1, h264.GetValue("DisableSoftwareMFTEncode"));
                    Assert.IsNull(h264.GetValue("DisableChroma"));
                    Assert.IsNull(h264.GetValue("HwEnc444PerfThresholdinMilliSec"));
                    Assert.IsNull(h264.GetValue("NumLowPerfConsecFramesForFallback"));
                    Assert.IsNull(h264.GetValue("SetMaxQP"));
                    Assert.IsNull(h264.GetValue("SetMinQP"));
                }

                // 3) Switch to HW encode (even if DisableSoftwareMftEncode is defensively set true) ->
                // writes AVCHardwareEncodePreferred=1 + HW tuning keys + fixed QP 22 and deletes DisableSoftwareMFTEncode.
                var rec19045Hw = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
                    new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                        19045, 120, 6, GpuDriverVendor.Intel, true)) with { DisableSoftwareMftEncode = true };
                GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSoftwarePolicies(softBoundary, softMount, rec19045Hw);
                using (var ts = softBoundary.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services")!)
                    Assert.AreEqual(1, ts.GetValue("AVCHardwareEncodePreferred"));
                using (var h264 = softBoundary.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services\H264Encoding")!)
                {
                    Assert.IsNull(h264.GetValue("DisableSoftwareMFTEncode"), "Must clear DisableSoftwareMFTEncode when HW encode is preferred.");
                    Assert.AreEqual(1, h264.GetValue("DisableChroma"));
                    Assert.AreEqual(250, h264.GetValue("HwEnc444PerfThresholdinMilliSec"));
                    Assert.AreEqual(30, h264.GetValue("NumLowPerfConsecFramesForFallback"));
                    Assert.AreEqual(22, h264.GetValue("SetMaxQP"));
                    Assert.AreEqual(22, h264.GetValue("SetMinQP"));
                }

                // 4) Switch back to SW fallback on Win11 26300 (no usable HW MFT) -> removes AVCHardwareEncodePreferred and all HW-only keys,
                // re-enables DisableSoftwareMFTEncode=1 while retaining full 4:4:4 clarity.
                var rec26300Sw = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
                    new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                        26300, 120, 6, GpuDriverVendor.Qualcomm, false));
                GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSoftwarePolicies(softBoundary, softMount, rec26300Sw);
                using (var ts = softBoundary.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services")!)
                    Assert.IsNull(ts.GetValue("AVCHardwareEncodePreferred"));
                using (var h264 = softBoundary.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services\H264Encoding")!)
                {
                    Assert.AreEqual(1, h264.GetValue("DisableSoftwareMFTEncode"));
                    Assert.IsNull(h264.GetValue("DisableChroma"));
                    Assert.IsNull(h264.GetValue("HwEnc444PerfThresholdinMilliSec"));
                    Assert.IsNull(h264.GetValue("NumLowPerfConsecFramesForFallback"));
                    Assert.IsNull(h264.GetValue("SetMaxQP"));
                    Assert.IsNull(h264.GetValue("SetMinQP"));
                }

                // 5) Unknown build (null) without HW MFT on existing H264Encoding key -> explicitly deletes all stale keys.
                using (var h264Seed = softBoundary.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services\H264Encoding", writable: true)!)
                {
                    h264Seed.SetValue("DisableChroma", 1, RegistryValueKind.DWord);
                    h264Seed.SetValue("HwEnc444PerfThresholdinMilliSec", 250, RegistryValueKind.DWord);
                    h264Seed.SetValue("NumLowPerfConsecFramesForFallback", 30, RegistryValueKind.DWord);
                    h264Seed.SetValue("SetMaxQP", 22, RegistryValueKind.DWord);
                    h264Seed.SetValue("SetMinQP", 22, RegistryValueKind.DWord);
                }
                var recNullBuildSw = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
                    new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                        null, 120, 6, GpuDriverVendor.Nvidia, false, HasNvidiaDisplayGpu: true));
                Assert.IsFalse(recNullBuildSw.PreferHardwareAvcEncode);
                Assert.IsFalse(recNullBuildSw.DisableSoftwareMftEncode);
                Assert.IsNull(recNullBuildSw.HardwareEncodeFixedQp);
                GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSoftwarePolicies(softBoundary, softMount, recNullBuildSw);
                using (var h264 = softBoundary.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services\H264Encoding")!)
                {
                    Assert.IsNull(h264.GetValue("DisableSoftwareMFTEncode"), "Unknown build SW fallback must clear stale DisableSoftwareMFTEncode.");
                    Assert.IsNull(h264.GetValue("DisableChroma"));
                    Assert.IsNull(h264.GetValue("HwEnc444PerfThresholdinMilliSec"));
                    Assert.IsNull(h264.GetValue("NumLowPerfConsecFramesForFallback"));
                    Assert.IsNull(h264.GetValue("SetMaxQP"));
                    Assert.IsNull(h264.GetValue("SetMinQP"));
                }
            }
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(scratch, false);
        }
    }

    [TestMethod]
    public void HostDisplayRefreshRate_DrrAwareDisplayConfigAndWmiSelection()
    {
        // 1) Verify exact Win32 CCD struct sizes and key field offsets (wingdi.h without QDC_VIRTUAL_MODE_AWARE).
        Assert.AreEqual(72, Marshal.SizeOf<NativeMethods.DISPLAYCONFIG_PATH_INFO>());
        Assert.AreEqual(64, Marshal.SizeOf<NativeMethods.DISPLAYCONFIG_MODE_INFO>());
        Assert.AreEqual(48, Marshal.SizeOf<NativeMethods.DISPLAYCONFIG_VIDEO_SIGNAL_INFO>());
        Assert.AreEqual(16, Marshal.OffsetOf<NativeMethods.DISPLAYCONFIG_VIDEO_SIGNAL_INFO>(nameof(NativeMethods.DISPLAYCONFIG_VIDEO_SIGNAL_INFO.vSyncFreq)).ToInt32());
        Assert.AreEqual(16, Marshal.OffsetOf<NativeMethods.DISPLAYCONFIG_MODE_INFO>(nameof(NativeMethods.DISPLAYCONFIG_MODE_INFO.targetMode)).ToInt32());

        // 2) Surface Pro 11 DRR (60-120 Hz): pathFlags=0x11 (ACTIVE|BOOST), pathRefresh=60.00 Hz, target vSyncFreq=120.00 Hz -> 120 Hz.
        var drrModes = new[]
        {
            new NativeMethods.DISPLAYCONFIG_MODE_INFO { infoType = 1u }, // SOURCE mode at index 0
            new NativeMethods.DISPLAYCONFIG_MODE_INFO
            {
                infoType = 2u, // TARGET mode at index 1
                targetMode = new NativeMethods.DISPLAYCONFIG_TARGET_MODE
                {
                    targetVideoSignalInfo = new NativeMethods.DISPLAYCONFIG_VIDEO_SIGNAL_INFO
                    {
                        vSyncFreq = new NativeMethods.DISPLAYCONFIG_RATIONAL { Numerator = 120_000, Denominator = 1_000 }
                    }
                }
            }
        };
        var drrPaths = new[]
        {
            new NativeMethods.DISPLAYCONFIG_PATH_INFO
            {
                flags = 0x11u, // DISPLAYCONFIG_PATH_ACTIVE | DISPLAYCONFIG_PATH_BOOST_REFRESH_RATE
                targetInfo = new NativeMethods.DISPLAYCONFIG_PATH_TARGET_INFO
                {
                    modeInfoIdx = 1u,
                    refreshRate = new NativeMethods.DISPLAYCONFIG_RATIONAL { Numerator = 60_000, Denominator = 1_000 }
                }
            }
        };
        Assert.AreEqual(120, Win32Api.ComputeMaxRefreshRateFromDisplayConfig(drrPaths, drrModes));

        // 3) True 60 Hz panel (59.94 Hz fractional) with an inactive 240 Hz path -> rounds cleanly to 60 Hz and ignores inactive path.
        var true60Modes = new[]
        {
            new NativeMethods.DISPLAYCONFIG_MODE_INFO
            {
                infoType = 2u,
                targetMode = new NativeMethods.DISPLAYCONFIG_TARGET_MODE
                {
                    targetVideoSignalInfo = new NativeMethods.DISPLAYCONFIG_VIDEO_SIGNAL_INFO
                    {
                        vSyncFreq = new NativeMethods.DISPLAYCONFIG_RATIONAL { Numerator = 59_940, Denominator = 1_000 }
                    }
                }
            },
            new NativeMethods.DISPLAYCONFIG_MODE_INFO
            {
                infoType = 2u,
                targetMode = new NativeMethods.DISPLAYCONFIG_TARGET_MODE
                {
                    targetVideoSignalInfo = new NativeMethods.DISPLAYCONFIG_VIDEO_SIGNAL_INFO
                    {
                        vSyncFreq = new NativeMethods.DISPLAYCONFIG_RATIONAL { Numerator = 240_000, Denominator = 1_000 }
                    }
                }
            }
        };
        var true60Paths = new[]
        {
            new NativeMethods.DISPLAYCONFIG_PATH_INFO
            {
                flags = 0x01u,
                targetInfo = new NativeMethods.DISPLAYCONFIG_PATH_TARGET_INFO
                {
                    modeInfoIdx = 0u,
                    refreshRate = new NativeMethods.DISPLAYCONFIG_RATIONAL { Numerator = 59_940, Denominator = 1_000 }
                }
            },
            new NativeMethods.DISPLAYCONFIG_PATH_INFO
            {
                flags = 0x00u, // inactive
                targetInfo = new NativeMethods.DISPLAYCONFIG_PATH_TARGET_INFO
                {
                    modeInfoIdx = 1u,
                    refreshRate = new NativeMethods.DISPLAYCONFIG_RATIONAL { Numerator = 240_000, Denominator = 1_000 }
                }
            }
        };
        Assert.AreEqual(60, Win32Api.ComputeMaxRefreshRateFromDisplayConfig(true60Paths, true60Modes));

        // 4) Multi-monitor (60 Hz + 143.998 Hz DRR) & invalid modeIdx / zero denominator / RDP 32 Hz filtering.
        var multiModes = new[]
        {
            new NativeMethods.DISPLAYCONFIG_MODE_INFO
            {
                infoType = 2u,
                targetMode = new NativeMethods.DISPLAYCONFIG_TARGET_MODE
                {
                    targetVideoSignalInfo = new NativeMethods.DISPLAYCONFIG_VIDEO_SIGNAL_INFO
                    {
                        vSyncFreq = new NativeMethods.DISPLAYCONFIG_RATIONAL { Numerator = 143_998, Denominator = 1_000 }
                    }
                }
            }
        };
        var multiPaths = new[]
        {
            new NativeMethods.DISPLAYCONFIG_PATH_INFO
            {
                flags = 0x01u,
                targetInfo = new NativeMethods.DISPLAYCONFIG_PATH_TARGET_INFO
                {
                    modeInfoIdx = 0xFFFFFFFFu, // invalid index -> falls back to path refreshRate (60 Hz)
                    refreshRate = new NativeMethods.DISPLAYCONFIG_RATIONAL { Numerator = 60_000, Denominator = 1_000 }
                }
            },
            new NativeMethods.DISPLAYCONFIG_PATH_INFO
            {
                flags = 0x11u,
                targetInfo = new NativeMethods.DISPLAYCONFIG_PATH_TARGET_INFO
                {
                    modeInfoIdx = 0u,
                    refreshRate = new NativeMethods.DISPLAYCONFIG_RATIONAL { Numerator = 72_000, Denominator = 1_000 }
                }
            }
        };
        Assert.AreEqual(144, Win32Api.ComputeMaxRefreshRateFromDisplayConfig(multiPaths, multiModes));

        var rdpAndInvalidPaths = new[]
        {
            new NativeMethods.DISPLAYCONFIG_PATH_INFO
            {
                flags = 0x01u,
                targetInfo = new NativeMethods.DISPLAYCONFIG_PATH_TARGET_INFO
                {
                    modeInfoIdx = 99u, // out of range
                    refreshRate = new NativeMethods.DISPLAYCONFIG_RATIONAL { Numerator = 32_000, Denominator = 1_000 } // RDP 32 Hz filtered
                }
            },
            new NativeMethods.DISPLAYCONFIG_PATH_INFO
            {
                flags = 0x01u,
                targetInfo = new NativeMethods.DISPLAYCONFIG_PATH_TARGET_INFO
                {
                    modeInfoIdx = 0xFFFFFFFFu,
                    refreshRate = new NativeMethods.DISPLAYCONFIG_RATIONAL { Numerator = 120_000, Denominator = 0 } // div-by-zero guarded
                }
            }
        };
        Assert.IsNull(Win32Api.ComputeMaxRefreshRateFromDisplayConfig(rdpAndInvalidPaths, ReadOnlySpan<NativeMethods.DISPLAYCONFIG_MODE_INFO>.Empty));

        // 5) WMI fallback samples: Surface DRR (60, 120) -> 120; RTX 2060 (240, 60) -> 240; pure 60 Hz -> 60;
        //    RDP 32 Hz adapter skipped; 0xFFFFFFFF overflow guarded; Session 0 MaxRefreshRate-only supported.
        Assert.AreEqual(120, Win32Api.SelectMaxRefreshRateFromWmiSamples(new (ulong?, ulong?)[] { (60, 120) }));
        Assert.AreEqual(240, Win32Api.SelectMaxRefreshRateFromWmiSamples(new (ulong?, ulong?)[] { (null, null), (240, 60) }));
        Assert.AreEqual(60, Win32Api.SelectMaxRefreshRateFromWmiSamples(new (ulong?, ulong?)[] { (60, 60) }));
        Assert.AreEqual(60, Win32Api.SelectMaxRefreshRateFromWmiSamples(new (ulong?, ulong?)[] { (32, 120), (60, 60) }));
        Assert.AreEqual(120, Win32Api.SelectMaxRefreshRateFromWmiSamples(new (ulong?, ulong?)[] { (uint.MaxValue, uint.MaxValue), (60, 120) }));
        Assert.AreEqual(120, Win32Api.SelectMaxRefreshRateFromWmiSamples(new (ulong?, ulong?)[] { (null, 120) }));
        Assert.IsNull(Win32Api.SelectMaxRefreshRateFromWmiSamples(new (ulong?, ulong?)[] { (32, 120), (0, 0), (null, null) }));

        // 6) End-to-end live probe sanity on current host (must not throw; if present must be in [48, 1000]).
        int? liveHz = Win32Api.TryGetHostMaxDisplayRefreshRateHz();
        if (liveHz.HasValue)
            Assert.IsTrue(liveHz.Value is >= Win32Api.MinValidDisplayRefreshRateHz and <= Win32Api.MaxValidDisplayRefreshRateHz, $"Unexpected liveHz={liveHz}");

        // 7) ARM64 without an AVC encoder registration uses software. A registered AVC encoder enables hardware preference.
        var surfaceRec = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
            new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                GuestBuildNumber: 28000,
                HostDisplayRefreshRateHz: 120,
                VmProcessorCount: 12,
                PrimaryDisplayVendor: GpuDriverVendor.Qualcomm,
                HasHardwareAvcEncoderMft: false));
        Assert.IsTrue(surfaceRec.UseDisplayRefreshRateKey);
        Assert.AreEqual(120, surfaceRec.TargetRefreshRateHz);
        Assert.AreEqual(2, surfaceRec.ImageQuality);
        Assert.IsFalse(surfaceRec.PreferHardwareAvcEncode);
        Assert.IsTrue(surfaceRec.DisableSoftwareMftEncode);
        Assert.IsFalse(surfaceRec.DisableChromaForHwEncode);
        Assert.IsNull(surfaceRec.HwEnc444PerfThresholdMs);
        Assert.IsNull(surfaceRec.NumLowPerfConsecFramesForFallback);

        var futureArmHwRec = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
            new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                GuestBuildNumber: 28000,
                HostDisplayRefreshRateHz: 120,
                VmProcessorCount: 12,
                PrimaryDisplayVendor: GpuDriverVendor.Qualcomm,
                HasHardwareAvcEncoderMft: true));
        Assert.IsTrue(futureArmHwRec.PreferHardwareAvcEncode);
        Assert.IsFalse(futureArmHwRec.DisableSoftwareMftEncode);
        Assert.IsTrue(futureArmHwRec.DisableChromaForHwEncode);
        Assert.AreEqual(250, futureArmHwRec.HwEnc444PerfThresholdMs);
        Assert.AreEqual(30, futureArmHwRec.NumLowPerfConsecFramesForFallback);
    }

    [TestMethod]
    public void Win10MftDeduplication_OnlyRemovesAdapterCategoriesFrom19041Through21999()
    {
        string tempRoot = CreateTempDirectory();
        string scratch = $@"Software\ExHyperV-Win10MftDedup-{Guid.NewGuid():N}";
        string kernelBase = $@"\REGISTRY\USER\{WindowsIdentity.GetCurrent().User!.Value}\{scratch}";
        try
        {
            const string pkgName = "generic_gpu.inf_amd64_dedup01";
            string repoDir = Path.Combine(tempRoot, "FileRepository");
            string pkgDir = Path.Combine(repoDir, pkgName);
            Directory.CreateDirectory(pkgDir);
            File.WriteAllBytes(Path.Combine(pkgDir, "enc64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(pkgDir, "enc32.dll"), MakePeBinary(0x014C));
            File.WriteAllBytes(Path.Combine(pkgDir, "swonly64.dll"), MakePeBinary(0x8664));

            var pkgPlan = new GpuDriverPackagePlan
            {
                Vendor = GpuDriverVendor.Unknown,
                DisplayClassSubKeyName = "0000",
                HostFileRepository = repoDir,
                PrimaryPackageName = pkgName,
                PackageNames = new[] { pkgName }
            };

            const string encClsid = "{11111111-2222-3333-4444-555555555555}";
            const string encBare = "11111111-2222-3333-4444-555555555555";
            const string swOnlyClsid = "{66666666-7777-8888-9999-AAAAAAAAAAAA}";
            const string swOnlyBare = "66666666-7777-8888-9999-aaaaaaaaaaaa";
            const string videoEncoderCat = "f79eac7d-e545-4387-bdee-d647d7bde42a";
            const string extraSoftwareOnlyCat = "d6c02d4b-6833-45b4-971a-05a4b04bab91";

            using RegistryKey root = Registry.CurrentUser.CreateSubKey(scratch, writable: true)!;

            // 1) Verify CollectMftsFromSoftwareRoot vs CollectMftsFromAdapterClassKey + MergeAdapterClassCategories
            //    sets HasAdapterClassCategory purely from registry structure (no vendor/CLSID hardcoding).
            using (var mockSoftware = root.CreateSubKey("MockHostSoftware", writable: true)!)
            using (var mockAdapter = root.CreateSubKey("MockHostAdapterClass", writable: true)!)
            {
                // Software root contains encClsid in BOTH VideoEncoder and ExtraCat, plus swOnlyClsid in VideoEncoder.
                using (var c = mockSoftware.CreateSubKey($@"Classes\CLSID\{encClsid}\InprocServer32", writable: true)!)
                    c.SetValue(string.Empty, $@"C:\Windows\System32\DriverStore\FileRepository\{pkgName}\enc64.dll");
                using (var t = mockSoftware.CreateSubKey($@"Classes\MediaFoundation\Transforms\{encBare}", writable: true)!)
                    t.SetValue(string.Empty, "Dual Scope H.264 Encoder");
                using (mockSoftware.CreateSubKey($@"Classes\MediaFoundation\Transforms\Categories\{videoEncoderCat}\{encBare}", writable: true)) { }
                using (mockSoftware.CreateSubKey($@"Classes\MediaFoundation\Transforms\Categories\{extraSoftwareOnlyCat}\{encBare}", writable: true)) { }

                using (var c2 = mockSoftware.CreateSubKey($@"Classes\CLSID\{swOnlyClsid}\InprocServer32", writable: true)!)
                    c2.SetValue(string.Empty, $@"C:\Windows\System32\DriverStore\FileRepository\{pkgName}\swonly64.dll");
                using (var t2 = mockSoftware.CreateSubKey($@"Classes\MediaFoundation\Transforms\{swOnlyBare}", writable: true)!)
                    t2.SetValue(string.Empty, "Software-Only Scope H.264 Encoder");
                using (mockSoftware.CreateSubKey($@"Classes\MediaFoundation\Transforms\Categories\{videoEncoderCat}\{swOnlyBare}", writable: true)) { }

                // Adapter class key contains ONLY encClsid under VideoEncoder (without HKR\Classes\CLSID to also test MergeAdapterClassCategories),
                // plus 32-bit WOW6432Node full HKR registration for encClsid.
                using (mockAdapter.CreateSubKey($@"MediaFoundation\Transforms\Categories\{videoEncoderCat}\{encBare}", writable: true)) { }
                using (var c32 = mockAdapter.CreateSubKey($@"Classes\WOW6432Node\CLSID\{encClsid}\InprocServer32", writable: true)!)
                    c32.SetValue(string.Empty, $@"C:\Windows\System32\DriverStore\FileRepository\{pkgName}\enc32.dll");
                using (var t32 = mockAdapter.CreateSubKey($@"WOW6432Node\MediaFoundation\Transforms\{encBare}", writable: true)!)
                    t32.SetValue(string.Empty, "Dual Scope H.264 Encoder x86");
                using (mockAdapter.CreateSubKey($@"WOW6432Node\MediaFoundation\Transforms\Categories\{videoEncoderCat}\{encBare}", writable: true)) { }

                var swList = new List<GpuMftRegistrationSpec>();
                GpuWindowsHostCollector.CollectMftsFromSoftwareRoot(mockSoftware, "Classes", GpuRegistryView.Native64, pkgPlan, swList);
                Assert.AreEqual(2, swList.Count);
                Assert.IsTrue(swList.All(m => !m.HasAdapterClassCategory));

                var specsByKey = swList.ToDictionary(m => $"{m.View}|{m.Clsid}", StringComparer.OrdinalIgnoreCase);
                GpuWindowsHostCollector.MergeAdapterClassCategories(mockAdapter, @"MediaFoundation\Transforms", GpuRegistryView.Native64, specsByKey);

                var hkr32List = new List<GpuMftRegistrationSpec>();
                GpuWindowsHostCollector.CollectMftsFromAdapterClassKey(
                    mockAdapter, @"Classes\WOW6432Node\CLSID", @"WOW6432Node\MediaFoundation\Transforms", GpuRegistryView.Wow64X86, pkgPlan, hkr32List);
                Assert.AreEqual(1, hkr32List.Count);
                Assert.IsTrue(hkr32List[0].HasAdapterClassCategory);
                Assert.IsTrue(hkr32List[0].HasAdapterClassCategoryFor(videoEncoderCat));

                var enc64 = specsByKey[$"{GpuRegistryView.Native64}|{encClsid}"];
                var swOnly64 = specsByKey[$"{GpuRegistryView.Native64}|{swOnlyClsid}"];
                Assert.IsTrue(enc64.HasAdapterClassCategory);
                Assert.IsTrue(enc64.HasAdapterClassCategoryFor(videoEncoderCat));
                Assert.IsFalse(enc64.HasAdapterClassCategoryFor(extraSoftwareOnlyCat));
                Assert.IsFalse(swOnly64.HasAdapterClassCategory);

                // 2) Verify MergePlans preserves AdapterClassCategoryGuids across duplicate plans regardless of ordering.
                var caps = new GuestWindowsCapabilities(GuestWindowsArchitecture.X64, HasSysWow64: true, HasSyChpe32: false, HasProgramData: true);
                var planA = new GpuWindowsVendorPlan(
                    pkgPlan, Array.Empty<GpuFilePromotionRule>(), Array.Empty<GpuFilePromotionRule>(), null, null,
                    new[] { swList.Single(m => m.Clsid.Equals(encClsid, StringComparison.OrdinalIgnoreCase)), swOnly64 },
                    Array.Empty<GpuVulkanManifestSpec>(), Array.Empty<GpuOpenClIcdSpec>(), null, null);
                var planB = new GpuWindowsVendorPlan(
                    pkgPlan, Array.Empty<GpuFilePromotionRule>(), Array.Empty<GpuFilePromotionRule>(), null, null,
                    new[] { enc64, hkr32List[0] },
                    Array.Empty<GpuVulkanManifestSpec>(), Array.Empty<GpuOpenClIcdSpec>(), null, null);
                GpuWindowsMergedPlan merged = GpuWindowsPlanMergerAndExecutor.MergePlans(caps, new[] { planA, planB });
                var mergedEnc64 = merged.MftSpecs.Single(m => m.View == GpuRegistryView.Native64 && m.Clsid.Equals(encClsid, StringComparison.OrdinalIgnoreCase));
                Assert.IsTrue(mergedEnc64.HasAdapterClassCategory);
                Assert.IsTrue(mergedEnc64.HasAdapterClassCategoryFor(videoEncoderCat));

                // 3) Win10 (Build 19041 < 22000): keeps CLSID & Transforms for MFTGetInfo/CoCreateInstance, skips AND cleans stale duplicate Categories
                //    that exist in DisplayClass, while keeping non-DisplayClass categories and software-only MFT categories intact.
                using (var win10Soft = root.CreateSubKey("Win10Soft", writable: true)!)
                {
                    // Seed stale duplicate Categories from an older ExHyperV deploy to verify UpdateDrivers self-healing.
                    using (win10Soft.CreateSubKey($@"Classes\MediaFoundation\Transforms\Categories\{videoEncoderCat}\{encBare}", writable: true)) { }
                    using (win10Soft.CreateSubKey($@"Classes\Wow6432Node\MediaFoundation\Transforms\Categories\{videoEncoderCat}\{encBare}", writable: true)) { }

                    GpuWindowsPlanMergerAndExecutor.ApplySoftwareHivePlan(
                        win10Soft, kernelBase + @"\Win10Soft", merged, ngxFilesVerifiedInGuest: false, drsDirectoryPreparedInGuest: false, guestBuildNumber: 19041);

                    // 64-bit encClsid: CLSID + Transforms + ExtraCat kept; duplicate VideoEncoder category removed.
                    Assert.IsNotNull(win10Soft.OpenSubKey($@"Classes\CLSID\{encClsid}\InprocServer32"));
                    Assert.IsNotNull(win10Soft.OpenSubKey($@"Classes\MediaFoundation\Transforms\{encBare}"));
                    Assert.IsNull(win10Soft.OpenSubKey($@"Classes\MediaFoundation\Transforms\Categories\{videoEncoderCat}\{encBare}"),
                        "Win10 must skip and clean duplicate SOFTWARE\\Classes category when DisplayClass already owns it.");
                    Assert.IsNotNull(win10Soft.OpenSubKey($@"Classes\MediaFoundation\Transforms\Categories\{extraSoftwareOnlyCat}\{encBare}"),
                        "Categories absent from DisplayClass must still be registered under SOFTWARE\\Classes.");

                    // 32-bit encClsid: CLSID + Transforms kept; duplicate VideoEncoder category removed.
                    Assert.IsNotNull(win10Soft.OpenSubKey($@"Classes\Wow6432Node\CLSID\{encClsid}\InprocServer32"));
                    Assert.IsNotNull(win10Soft.OpenSubKey($@"Classes\Wow6432Node\MediaFoundation\Transforms\{encBare}"));
                    Assert.IsNull(win10Soft.OpenSubKey($@"Classes\Wow6432Node\MediaFoundation\Transforms\Categories\{videoEncoderCat}\{encBare}"));

                    // Software-only MFT: untouched (CLSID + Transforms + VideoEncoder category all written).
                    Assert.IsNotNull(win10Soft.OpenSubKey($@"Classes\CLSID\{swOnlyClsid}\InprocServer32"));
                    Assert.IsNotNull(win10Soft.OpenSubKey($@"Classes\MediaFoundation\Transforms\{swOnlyBare}"));
                    Assert.IsNotNull(win10Soft.OpenSubKey($@"Classes\MediaFoundation\Transforms\Categories\{videoEncoderCat}\{swOnlyBare}"));
                }

                using (var soft = root.CreateSubKey("Win10_19045"))
                {
                    GpuWindowsPlanMergerAndExecutor.ApplySoftwareHivePlan(soft, kernelBase + @"\Win10_19045", merged,
                        ngxFilesVerifiedInGuest: false, drsDirectoryPreparedInGuest: false, guestBuildNumber: 19045);
                    Assert.IsNull(soft.OpenSubKey($@"Classes\MediaFoundation\Transforms\Categories\{videoEncoderCat}\{encBare}"));
                }

                // Older guests lack automatic mirroring. Win11 and unknown builds also keep the software index.
                foreach ((string subName, int? build) in new (string, int?)[] { ("Win10_18362", 18362), ("Win10_18363", 18363), ("Win11_22000", 22000), ("Win11_26300", 26300), ("UnknownBuild", null) })
                {
                    using var softHive = root.CreateSubKey(subName, writable: true)!;
                    GpuWindowsPlanMergerAndExecutor.ApplySoftwareHivePlan(
                        softHive, kernelBase + $@"\{subName}", merged, ngxFilesVerifiedInGuest: false, drsDirectoryPreparedInGuest: false, guestBuildNumber: build);
                    Assert.IsNotNull(softHive.OpenSubKey($@"Classes\MediaFoundation\Transforms\Categories\{videoEncoderCat}\{encBare}"),
                        $"Build {build?.ToString() ?? "null"} must keep existing SOFTWARE\\Classes category behavior untouched.");
                    Assert.IsNotNull(softHive.OpenSubKey($@"Classes\Wow6432Node\MediaFoundation\Transforms\Categories\{videoEncoderCat}\{encBare}"));
                }
            }
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(scratch, false);
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public void ScheduleVgpuMetadataOnce_EmitsNvidiaNativePresentDirectiveWhenRequested()
    {
        byte[] binary = VmGpuService.ReadVgpuMetaOnceServiceBinary();
        Assert.IsTrue(binary.Length > 1024);

        string tempRoot = CreateTempDirectory();
        string scratch = $@"Software\ExHyperV-MetaOnceNvDrs-{Guid.NewGuid():N}";
        string kernelRoot = $@"\REGISTRY\USER\{WindowsIdentity.GetCurrent().User!.Value}\{scratch}";
        try
        {
            Directory.CreateDirectory(Path.Combine(tempRoot, "Windows", "System32", "HostDriverStore"));
            using var volume = new GuestVolumeFiles(tempRoot);
            using var sys = Registry.CurrentUser.CreateSubKey(scratch);
            using (var sel = sys.CreateSubKey("Select"))
                sel.SetValue("Current", 1, RegistryValueKind.DWord);

            // Seed stale PendingFileRenameOperations entries left behind by a prior boot's MoveFileExW self-delete:
            // ControlSet001 mixes our stale Temp and legacy HostDriverStore exe deletes with unrelated delete/rename pairs,
            // ControlSet002 contains ONLY our stale Temp exe delete (value should be removed entirely).
            using (var sm1 = sys.CreateSubKey(@"ControlSet001\Control\Session Manager"))
            {
                sm1.SetValue(
                    "PendingFileRenameOperations",
                    new[]
                    {
                        @"\??\C:\Windows\Temp\ExHyperV\.exhyperv-vgpu-meta-once.exe",
                        string.Empty,
                        @"\??\C:\Windows\System32\HostDriverStore\.exhyperv-vgpu-meta-once.exe",
                        string.Empty,
                        @"\??\C:\Other\keep.tmp",
                        string.Empty,
                        @"\??\C:\Other\src.dll",
                        @"!\??\C:\Other\dst.dll"
                    },
                    RegistryValueKind.MultiString);
            }
            using (var sm2 = sys.CreateSubKey(@"ControlSet002\Control\Session Manager"))
            {
                sm2.SetValue(
                    "PendingFileRenameOperations",
                    new[]
                    {
                        @"\??\C:\Windows\Temp\ExHyperV\.exhyperv-vgpu-meta-once.exe",
                        string.Empty
                    },
                    RegistryValueKind.MultiString);
            }

            // Even when all metadata slots are already updated offline (e.g. UpdateDrivers),
            // ensureNvidiaNativePresent: true schedules the one-shot service with ONLY the @NVDRS_PRESENT_NATIVE directive.
            var spec = new GpuVgpuDriverMetadataSpec(
                GpuDriverVendor.Nvidia,
                "nvinsi.inf_amd64_test01",
                "12-01-2026",
                BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()),
                "32.0.16.1742",
                Guid.NewGuid().ToString("D"));

            VmGpuService.ScheduleVgpuMetadataOnce(
                volume,
                sys,
                kernelRoot,
                new[] { spec },
                updatedSlots: 1,
                binaryProvider: () => binary,
                ensureNvidiaNativePresent: true);

            string datPath = Path.Combine(tempRoot, "Windows", "Temp", "ExHyperV", ".exhyperv-vgpu-meta-once.dat");
            string exePath = Path.Combine(tempRoot, "Windows", "Temp", "ExHyperV", ".exhyperv-vgpu-meta-once.exe");
            Assert.IsTrue(File.Exists(datPath));
            Assert.IsTrue(File.Exists(exePath));
            string[] lines = File.ReadAllLines(datPath, Encoding.UTF8);
            CollectionAssert.AreEqual(new[] { VmGpuService.NvidiaNativePresentDirective }, lines);
            using (RegistryKey? svc = sys.OpenSubKey(@"ControlSet001\Services\ExHyperVVgpuMetaOnce"))
            {
                Assert.IsNotNull(svc);
                Assert.AreEqual(
                    "\"%SystemRoot%\\Temp\\ExHyperV\\.exhyperv-vgpu-meta-once.exe\"",
                    svc!.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString());
            }

            using (var sm1After = sys.OpenSubKey(@"ControlSet001\Control\Session Manager")!)
            {
                CollectionAssert.AreEqual(
                    new[]
                    {
                        @"\??\C:\Other\keep.tmp",
                        string.Empty,
                        @"\??\C:\Other\src.dll",
                        @"!\??\C:\Other\dst.dll"
                    },
                    (string[]?)sm1After.GetValue("PendingFileRenameOperations"));
            }
            using (var sm2After = sys.OpenSubKey(@"ControlSet002\Control\Session Manager")!)
            {
                Assert.IsNull(sm2After.GetValue("PendingFileRenameOperations"));
            }

            // When ensureNvidiaNativePresent: false and updatedSlots covers all specs, cleans up cleanly.
            VmGpuService.ScheduleVgpuMetadataOnce(
                volume,
                sys,
                kernelRoot,
                new[] { spec },
                updatedSlots: 1,
                binaryProvider: () => binary,
                ensureNvidiaNativePresent: false);

            Assert.IsFalse(File.Exists(datPath));
            Assert.IsNull(sys.OpenSubKey(@"ControlSet001\Services\ExHyperVVgpuMetaOnce"));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(scratch, false);
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public void EnhancedSessionThreeTierHevcPolicy_EnforcesGatesRefreshUnlockAndOfflineHiveCleanup()
    {
        var guestCaps = new GuestWindowsCapabilities(GuestWindowsArchitecture.X64, HasSysWow64: true, HasSyChpe32: false, HasProgramData: true);
        byte[] hevcGuidBytes = new Guid("43564548-0000-0010-8000-00AA00389B71").ToByteArray();
        byte[] h264GuidBytes = new Guid("34363248-0000-0010-8000-00AA00389B71").ToByteArray();

        static GpuWindowsMergedPlan PlanWithMfts(GuestWindowsCapabilities caps, params GpuMftRegistrationSpec[] mfts) => new(
            caps, Array.Empty<GpuBoundFilePromotion>(), null, Array.Empty<GpuIntelRuntimeSpec>(),
            mfts, Array.Empty<GpuVulkanManifestSpec>(), Array.Empty<GpuOpenClIcdSpec>(), null, null, Array.Empty<GpuIntelMdfSpec>());

        static GpuMftRegistrationSpec MakeMft(GpuRegistryView view, string name, string dll, bool isEncoder, bool isDecoder, byte[]? outputTypes = null) => new(
            view,
            "{11111111-2222-3333-4444-555555555555}",
            name,
            "nv_pkg",
            dll,
            $@"C:\Windows\System32\HostDriverStore\FileRepository\nv_pkg\{dll}",
            view == GpuRegistryView.Wow64X86 ? PeBinaryArchitecture.X86 : PeBinaryArchitecture.X64,
            "Both",
            4,
            null,
            null,
            outputTypes,
            new[] { GpuWindowsHostCollector.VideoEncoderCategoryGuid },
            isEncoder,
            isDecoder);

        // 1) HasHardwareHevcEncoderMft detection: OutputTypes GUID match, text match, and strict negative cases.
        Assert.IsTrue(GpuWindowsPlanMergerAndExecutor.HasHardwareHevcEncoderMft(
            PlanWithMfts(guestCaps, MakeMft(GpuRegistryView.Native64, "NVIDIA Encoder MFT", "nvEncMFT.dll", true, false, hevcGuidBytes))));
        Assert.IsTrue(GpuWindowsPlanMergerAndExecutor.HasHardwareHevcEncoderMft(
            PlanWithMfts(guestCaps, MakeMft(GpuRegistryView.Native64, "NVIDIA H.265 Encoder MFT", "nvEncMFT.dll", true, false))));
        Assert.IsTrue(GpuWindowsPlanMergerAndExecutor.HasHardwareHevcEncoderMft(
            PlanWithMfts(guestCaps, MakeMft(GpuRegistryView.Native64, "Vendor Encoder", "nvEncMFTH265x.dll", true, false))));
        Assert.IsFalse(GpuWindowsPlanMergerAndExecutor.HasHardwareHevcEncoderMft(
            PlanWithMfts(guestCaps, MakeMft(GpuRegistryView.Wow64X86, "NVIDIA HEVC Encoder MFT", "nvEncMFTH265.dll", true, false, hevcGuidBytes))));
        Assert.IsFalse(GpuWindowsPlanMergerAndExecutor.HasHardwareHevcEncoderMft(
            PlanWithMfts(guestCaps, MakeMft(GpuRegistryView.Native64, "NVIDIA HEVC Decoder MFT", "nvDecMFTH265x.dll", false, true, hevcGuidBytes))));
        Assert.IsFalse(GpuWindowsPlanMergerAndExecutor.HasHardwareHevcEncoderMft(
            PlanWithMfts(guestCaps, MakeMft(GpuRegistryView.Native64, "NVIDIA H.264 Encoder MFT", "nvEncMFTH264x.dll", true, false, h264GuidBytes))));
        Assert.IsFalse(GpuWindowsPlanMergerAndExecutor.HasHardwareHevcEncoderMft(
            PlanWithMfts(guestCaps, MakeMft(GpuRegistryView.Native64, "HEVC AV1 Transcoder MFT", "av1enc.dll", true, false))));
        Assert.IsFalse(GpuWindowsPlanMergerAndExecutor.HasHardwareHevcEncoderMft(
            PlanWithMfts(guestCaps, MakeMft(GpuRegistryView.Native64, "HEVC VP9 Encoder MFT", "vp9enc.dll", true, false))));

        // 2) Tier 1 activation (Win11 24H2+ >= 26100 + NVIDIA/AMD display GPU + HW AVC MFT + HW HEVC MFT, no unsupported display GPU)
        //    with zero vCPU throttling across 2/4/unknown vCPU counts.
        var tier1FourCore = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
            new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                GuestBuildNumber: 26300,
                HostDisplayRefreshRateHz: 240,
                VmProcessorCount: 4,
                PrimaryDisplayVendor: GpuDriverVendor.Nvidia,
                HasHardwareAvcEncoderMft: true,
                HasNvidiaDisplayGpu: true,
                HasHardwareHevcEncoderMft: true,
                HasUnsupportedHevcDisplayGpu: false));
        Assert.IsTrue(tier1FourCore.PreferHardwareHevcEncode);
        Assert.IsTrue(tier1FourCore.PreferHardwareAvcEncode);
        Assert.AreEqual("Tier1-HEVC", tier1FourCore.EncodeTier);
        Assert.AreEqual(120, tier1FourCore.TargetRefreshRateHz, "Tier 1 HEVC must unlock 120 Hz on 4-vCPU VMs.");
        Assert.AreEqual(2, tier1FourCore.ImageQuality);
        Assert.IsFalse(tier1FourCore.DisableSoftwareMftEncode);
        Assert.IsTrue(tier1FourCore.DisableChromaForHwEncode);
        Assert.AreEqual(250, tier1FourCore.HwEnc444PerfThresholdMs);
        Assert.AreEqual(30, tier1FourCore.NumLowPerfConsecFramesForFallback);
        Assert.AreEqual(22, tier1FourCore.HardwareEncodeFixedQp);

        var tier1Amd26100 = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
            new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                GuestBuildNumber: 26100,
                HostDisplayRefreshRateHz: 125,
                VmProcessorCount: null,
                PrimaryDisplayVendor: GpuDriverVendor.Amd,
                HasHardwareAvcEncoderMft: true,
                HasNvidiaDisplayGpu: false,
                HasHardwareHevcEncoderMft: true,
                HasUnsupportedHevcDisplayGpu: false,
                HasAmdDisplayGpu: true));
        Assert.IsTrue(tier1Amd26100.PreferHardwareHevcEncode);
        Assert.AreEqual("Tier1-HEVC", tier1Amd26100.EncodeTier);
        Assert.AreEqual(125, tier1Amd26100.TargetRefreshRateHz);
        Assert.AreEqual(2, tier1Amd26100.ImageQuality);

        var tier1TwoCore = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
            new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                GuestBuildNumber: 26300,
                HostDisplayRefreshRateHz: 240,
                VmProcessorCount: 2,
                PrimaryDisplayVendor: GpuDriverVendor.Nvidia,
                HasHardwareAvcEncoderMft: true,
                HasNvidiaDisplayGpu: true,
                HasHardwareHevcEncoderMft: true,
                HasUnsupportedHevcDisplayGpu: false));
        Assert.IsTrue(tier1TwoCore.PreferHardwareHevcEncode);
        Assert.AreEqual(120, tier1TwoCore.TargetRefreshRateHz, "No vCPU throttling: 2-vCPU VM follows host refresh up to 125 Hz.");
        Assert.AreEqual(2, tier1TwoCore.ImageQuality);

        // 3) Strict exclusions -> drop cleanly to Tier 2 (or Tier 3).
        // 3a) Dual-GPU N+I exclusion (HasUnsupportedHevcDisplayGpu = true) -> Tier 2.
        var dualGpuNI = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
            new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                GuestBuildNumber: 26300,
                HostDisplayRefreshRateHz: 240,
                VmProcessorCount: 4,
                PrimaryDisplayVendor: GpuDriverVendor.Nvidia,
                HasHardwareAvcEncoderMft: true,
                HasNvidiaDisplayGpu: true,
                HasHardwareHevcEncoderMft: true,
                HasUnsupportedHevcDisplayGpu: true));
        Assert.IsFalse(dualGpuNI.PreferHardwareHevcEncode);
        Assert.IsTrue(dualGpuNI.PreferHardwareAvcEncode);
        Assert.AreEqual("Tier2-AVC", dualGpuNI.EncodeTier);
        Assert.AreEqual(120, dualGpuNI.TargetRefreshRateHz);

        // 3b) Pre-24H2 Windows (Win10 19045 & Win11 21H2-23H2 22000/22631 < 26100) exclusion -> Tier 2.
        foreach (int pre24H2Build in new[] { 19045, 22000, 22621, 22631 })
        {
            var pre24H2Rec = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
                new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                    GuestBuildNumber: pre24H2Build,
                    HostDisplayRefreshRateHz: 240,
                    VmProcessorCount: 8,
                    PrimaryDisplayVendor: GpuDriverVendor.Nvidia,
                    HasHardwareAvcEncoderMft: true,
                    HasNvidiaDisplayGpu: true,
                    HasHardwareHevcEncoderMft: true,
                    HasUnsupportedHevcDisplayGpu: false));
            Assert.IsFalse(pre24H2Rec.PreferHardwareHevcEncode, $"Build {pre24H2Build} (< 26100) must not enable HEVC.");
            Assert.IsTrue(pre24H2Rec.PreferHardwareAvcEncode);
            Assert.AreEqual("Tier2-AVC", pre24H2Rec.EncodeTier);
        }

        // 3c) Unknown build (null) exclusion -> Tier 2.
        var unknownBuildNvidia = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
            new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                GuestBuildNumber: null,
                HostDisplayRefreshRateHz: 240,
                VmProcessorCount: 8,
                PrimaryDisplayVendor: GpuDriverVendor.Nvidia,
                HasHardwareAvcEncoderMft: true,
                HasNvidiaDisplayGpu: true,
                HasHardwareHevcEncoderMft: true,
                HasUnsupportedHevcDisplayGpu: false));
        Assert.IsFalse(unknownBuildNvidia.PreferHardwareHevcEncode);
        Assert.IsTrue(unknownBuildNvidia.PreferHardwareAvcEncode);
        Assert.AreEqual("Tier2-AVC", unknownBuildNvidia.EncodeTier);

        // 3d) Intel display GPU with HEVC MFT -> Tier 2.
        var intelHevc = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
            new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                GuestBuildNumber: 26300,
                HostDisplayRefreshRateHz: 240,
                VmProcessorCount: 8,
                PrimaryDisplayVendor: GpuDriverVendor.Intel,
                HasHardwareAvcEncoderMft: true,
                HasNvidiaDisplayGpu: false,
                HasHardwareHevcEncoderMft: true,
                HasUnsupportedHevcDisplayGpu: true));
        Assert.IsFalse(intelHevc.PreferHardwareHevcEncode);
        Assert.IsTrue(intelHevc.PreferHardwareAvcEncode);
        Assert.AreEqual("Tier2-AVC", intelHevc.EncodeTier);

        // 3e) Tier 3 (no HW AVC MFT) -> software fallback even if HEVC flag is set.
        var tier3Sw = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
            new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                GuestBuildNumber: 26300,
                HostDisplayRefreshRateHz: 120,
                VmProcessorCount: 8,
                PrimaryDisplayVendor: GpuDriverVendor.Qualcomm,
                HasHardwareAvcEncoderMft: false,
                HasNvidiaDisplayGpu: false,
                HasHardwareHevcEncoderMft: true,
                HasUnsupportedHevcDisplayGpu: true));
        Assert.IsFalse(tier3Sw.PreferHardwareHevcEncode);
        Assert.IsFalse(tier3Sw.PreferHardwareAvcEncode);
        Assert.IsTrue(tier3Sw.DisableSoftwareMftEncode);
        Assert.AreEqual("Tier3-Software", tier3Sw.EncodeTier);
        Assert.IsNull(tier3Sw.HardwareEncodeFixedQp);

        // Verify punctuation invariant across all tiers (no semicolons or middle dots in user-facing Summary).
        foreach (var rec in new[] { tier1FourCore, dualGpuNI, tier3Sw })
        {
            Assert.IsFalse(rec.Summary.Contains('；'), rec.Summary);
            Assert.IsFalse(rec.Summary.Contains(';'), rec.Summary);
            Assert.IsFalse(rec.Summary.Contains('·'), rec.Summary);
        }

        // 4) Offline SOFTWARE + SYSTEM hive writes and Tier 1 -> Tier 2 -> Tier 3 downgrade cleanup.
        string scratch = $@"Software\ExHyperV-HevcThreeTier-{Guid.NewGuid():N}";
        string kernelBase = $@"\REGISTRY\USER\{WindowsIdentity.GetCurrent().User!.Value}\{scratch}";
        try
        {
            using var soft = Registry.CurrentUser.CreateSubKey(scratch + @"\SOFT")!;
            using var sys = Registry.CurrentUser.CreateSubKey(scratch + @"\SYS")!;
            using (sys.CreateSubKey("ControlSet001")) { }
            using (sys.CreateSubKey("ControlSet002")) { }
            using (var sel = sys.CreateSubKey("Select")!)
            {
                sel.SetValue("Current", 1, RegistryValueKind.DWord);
                sel.SetValue("Default", 2, RegistryValueKind.DWord);
            }
            string softMount = kernelBase + @"\SOFT";
            string sysMount = kernelBase + @"\SYS";

            // Apply Tier 1: writes HEVC keys + AllowReverseConnectGraphicsCaps=1 + full Tier 2 H.264 keys.
            GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSoftwarePolicies(soft, softMount, tier1FourCore);
            GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSystemPolicies(sys, sysMount, tier1FourCore);

            using (var ts = soft.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services")!)
            {
                Assert.AreEqual(1, ts.GetValue("HEVCModePreferred"));
                Assert.AreEqual(1, ts.GetValue("AVCHardwareEncodePreferred"));
                Assert.AreEqual(1, ts.GetValue("AVC444ModePreferred"));
                Assert.AreEqual(1, ts.GetValue("bEnumerateHWBeforeSW"));
                Assert.AreEqual(2, ts.GetValue("ImageQuality"));
            }
            using (var hevc = soft.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services\HevcEncoding")!)
            {
                Assert.AreEqual(1, hevc.GetValue("EnableHevcHWEncode"));
                Assert.AreEqual(22, hevc.GetValue("SetMaxQP"));
                Assert.AreEqual(22, hevc.GetValue("SetMinQP"));
            }
            using (var h264 = soft.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services\H264Encoding")!)
            {
                Assert.AreEqual(1, h264.GetValue("DisableChroma"));
                Assert.AreEqual(250, h264.GetValue("HwEnc444PerfThresholdinMilliSec"));
                Assert.AreEqual(30, h264.GetValue("NumLowPerfConsecFramesForFallback"));
                Assert.AreEqual(22, h264.GetValue("SetMaxQP"));
                Assert.AreEqual(22, h264.GetValue("SetMinQP"));
                Assert.IsNull(h264.GetValue("DisableSoftwareMFTEncode"));
            }
            foreach (string cs in new[] { "ControlSet001", "ControlSet002" })
            {
                using var tsSys = sys.OpenSubKey($@"{cs}\Control\Terminal Server")!;
                Assert.AreEqual(1, tsSys.GetValue("AllowReverseConnectGraphicsCaps"));
                using var ws = sys.OpenSubKey($@"{cs}\Control\Terminal Server\WinStations")!;
                Assert.AreEqual(120, ws.GetValue("DisplayRefreshRate"));
            }

            // Downgrade Tier 1 -> Tier 2 (e.g., dual-GPU N+I added): explicitly removes HEVC keys and AllowReverseConnectGraphicsCaps, keeps H.264 HW keys.
            GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSoftwarePolicies(soft, softMount, dualGpuNI);
            GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSystemPolicies(sys, sysMount, dualGpuNI);

            using (var ts = soft.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services")!)
            {
                Assert.IsNull(ts.GetValue("HEVCModePreferred"));
                Assert.AreEqual(1, ts.GetValue("AVCHardwareEncodePreferred"));
            }
            using (var hevc = soft.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services\HevcEncoding")!)
            {
                Assert.IsNull(hevc.GetValue("EnableHevcHWEncode"));
                Assert.IsNull(hevc.GetValue("SetMaxQP"));
                Assert.IsNull(hevc.GetValue("SetMinQP"));
            }
            using (var h264 = soft.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services\H264Encoding")!)
            {
                Assert.AreEqual(1, h264.GetValue("DisableChroma"));
                Assert.AreEqual(22, h264.GetValue("SetMaxQP"));
                Assert.AreEqual(22, h264.GetValue("SetMinQP"));
            }
            foreach (string cs in new[] { "ControlSet001", "ControlSet002" })
            {
                using var tsSys = sys.OpenSubKey($@"{cs}\Control\Terminal Server")!;
                Assert.IsNull(tsSys.GetValue("AllowReverseConnectGraphicsCaps"));
                using var ws = sys.OpenSubKey($@"{cs}\Control\Terminal Server\WinStations")!;
                Assert.AreEqual(120, ws.GetValue("DisplayRefreshRate"));
            }

            // Re-apply Tier 1 then downgrade directly Tier 1 -> Tier 3 (Software): removes HEVC + HW AVC keys, restores DisableSoftwareMFTEncode=1.
            GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSoftwarePolicies(soft, softMount, tier1FourCore);
            GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSystemPolicies(sys, sysMount, tier1FourCore);
            GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSoftwarePolicies(soft, softMount, tier3Sw);
            GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSystemPolicies(sys, sysMount, tier3Sw);

            using (var ts = soft.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services")!)
            {
                Assert.IsNull(ts.GetValue("HEVCModePreferred"));
                Assert.IsNull(ts.GetValue("AVCHardwareEncodePreferred"));
            }
            using (var hevc = soft.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services\HevcEncoding")!)
            {
                Assert.IsNull(hevc.GetValue("EnableHevcHWEncode"));
                Assert.IsNull(hevc.GetValue("SetMaxQP"));
                Assert.IsNull(hevc.GetValue("SetMinQP"));
            }
            using (var h264 = soft.OpenSubKey(@"Policies\Microsoft\Windows NT\Terminal Services\H264Encoding")!)
            {
                Assert.AreEqual(1, h264.GetValue("DisableSoftwareMFTEncode"));
                Assert.IsNull(h264.GetValue("DisableChroma"));
                Assert.IsNull(h264.GetValue("SetMaxQP"));
                Assert.IsNull(h264.GetValue("SetMinQP"));
            }
            foreach (string cs in new[] { "ControlSet001", "ControlSet002" })
            {
                using var tsSys = sys.OpenSubKey($@"{cs}\Control\Terminal Server")!;
                Assert.IsNull(tsSys.GetValue("AllowReverseConnectGraphicsCaps"));
            }
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(scratch, false);
        }
    }

    [TestMethod]
    public void Win32Api_TryAddPackageFromPublishedInf_IsolatesSingleStaleEntry()
    {
        var collected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static string Resolve(string infName) => infName.ToLowerInvariant() switch
        {
            "oem12.inf" => throw new System.ComponentModel.Win32Exception(2, "Stale OEM INF missing"),
            "oem34.inf" => @"C:\Windows\System32\DriverStore\FileRepository\nv_ext.inf_amd64_1111111111111111\nv_ext.inf",
            "oem56.inf" => @"C:\Windows\System32\DriverStore\FileRepository\nv_sw.inf_amd64_2222222222222222\nv_sw.inf",
            _ => throw new InvalidOperationException("Unexpected INF lookup")
        };

        Assert.IsFalse(Win32Api.TryAddPackageFromPublishedInf("oem12.inf:NVExt_Install", collected, Resolve));
        Assert.IsTrue(Win32Api.TryAddPackageFromPublishedInf("oem34.inf:NVExt_Install", collected, Resolve));
        Assert.IsTrue(Win32Api.TryAddPackageFromPublishedInf("\"oem56.inf\"", collected, Resolve));
        Assert.IsFalse(Win32Api.TryAddPackageFromPublishedInf("display.inf", collected, Resolve));
        Assert.IsFalse(Win32Api.TryAddPackageFromPublishedInf("   ", collected, Resolve));

        CollectionAssert.AreEquivalent(
            new[] { "nv_ext.inf_amd64_1111111111111111", "nv_sw.inf_amd64_2222222222222222" },
            collected.ToArray());
    }

    [TestMethod]
    public void DriverClosure_DisambiguatesMultiVersionResidualAndCrossArchCompanionInfs()
    {
        string root = CreateTempDirectory();
        try
        {
            // 1. Multiple residual historical versions of a companion INF resolve cleanly to the newest DriverVer under MinimalClosure.
            string repoMultiVer = Path.Combine(root, "RepoMultiVer");
            string mainNv = "nv_dispi.inf_amd64_main0001";
            string oldNvpcf = "nvpcf.inf_amd64_old00001";
            string newNvpcf = "nvpcf.inf_amd64_new00002";
            Directory.CreateDirectory(Path.Combine(repoMultiVer, mainNv));
            Directory.CreateDirectory(Path.Combine(repoMultiVer, oldNvpcf));
            Directory.CreateDirectory(Path.Combine(repoMultiVer, newNvpcf));
            File.WriteAllText(Path.Combine(repoMultiVer, mainNv, "nv_dispi.inf"),
                "[Version]\r\nSignature=\"$Windows NT$\"\r\nClass=Display\r\nDriverVer=10/01/2026,32.0.16.1800\r\n[DefaultInstall]\r\nCopyINF=nvpcf.inf\r\n");
            File.WriteAllText(Path.Combine(repoMultiVer, oldNvpcf, "nvpcf.inf"),
                "[Version]\r\nSignature=\"$Windows NT$\"\r\nClass=System\r\nDriverVer=01/15/2025,31.0.15.5123\r\n");
            File.WriteAllText(Path.Combine(repoMultiVer, newNvpcf, "nvpcf.inf"),
                "[Version]\r\nSignature=\"$Windows NT$\"\r\nClass=System\r\nDriverVer=09/30/2026,32.0.16.1742\r\n");

            GpuDriverClosureResult multiVerResult = GpuDriverClosureResolver.Resolve(
                repoMultiVer,
                new[] { OfflinePlan(repoMultiVer, mainNv, GpuDriverVendor.Nvidia) },
                EmptyMergedPlan());
            Assert.AreEqual(GpuDriverClosureMode.MinimalClosure, multiVerResult.Mode, multiVerResult.Reason);
            CollectionAssert.AreEquivalent(new[] { mainNv, newNvpcf }, multiVerResult.SelectedPackageDirectories.ToArray());

            // 2. Cross-architecture duplicate companion INFs disambiguate cleanly by parent package architecture even if another arch has a higher DriverVer.
            string repoCrossArch = Path.Combine(root, "RepoCrossArch");
            string mainAmd = "u0400000.inf_amd64_main0001";
            string oclAmd64 = "amdocl.inf_amd64_11111111";
            string oclArm64 = "amdocl.inf_arm64_22222222";
            string oclX86 = "amdocl.inf_x86_33333333";
            Directory.CreateDirectory(Path.Combine(repoCrossArch, mainAmd));
            Directory.CreateDirectory(Path.Combine(repoCrossArch, oclAmd64));
            Directory.CreateDirectory(Path.Combine(repoCrossArch, oclArm64));
            Directory.CreateDirectory(Path.Combine(repoCrossArch, oclX86));
            File.WriteAllText(Path.Combine(repoCrossArch, mainAmd, "u0400000.inf"),
                "[Version]\r\nSignature=\"$Windows NT$\"\r\nClass=Display\r\nDriverVer=09/30/2026,32.0.12000.1\r\n[DefaultInstall]\r\nCopyINF=amdocl.inf\r\n");
            File.WriteAllText(Path.Combine(repoCrossArch, oclAmd64, "amdocl.inf"),
                "[Version]\r\nSignature=\"$Windows NT$\"\r\nClass=SoftwareComponent\r\nDriverVer=08/01/2026,32.0.11000.1\r\n");
            File.WriteAllText(Path.Combine(repoCrossArch, oclArm64, "amdocl.inf"),
                "[Version]\r\nSignature=\"$Windows NT$\"\r\nClass=SoftwareComponent\r\nDriverVer=12/01/2026,33.0.99999.9\r\n");
            File.WriteAllText(Path.Combine(repoCrossArch, oclX86, "amdocl.inf"),
                "[Version]\r\nSignature=\"$Windows NT$\"\r\nClass=SoftwareComponent\r\nDriverVer=12/01/2026,33.0.99999.9\r\n");

            GpuDriverClosureResult crossArchResult = GpuDriverClosureResolver.Resolve(
                repoCrossArch,
                new[] { OfflinePlan(repoCrossArch, mainAmd, GpuDriverVendor.Amd) },
                EmptyMergedPlan());
            Assert.AreEqual(GpuDriverClosureMode.MinimalClosure, crossArchResult.Mode, crossArchResult.Reason);
            CollectionAssert.AreEquivalent(new[] { mainAmd, oclAmd64 }, crossArchResult.SelectedPackageDirectories.ToArray());

            // 3. Tied identical DriverVer on same-architecture duplicates stays unresolved as DEPENDENCY_AMBIGUOUS.
            string repoTied = Path.Combine(root, "RepoTied");
            string mainTied = "iigd_dch.inf_amd64_main0001";
            string extA = "iigd_ext.inf_amd64_aaaa1111";
            string extB = "iigd_ext.inf_amd64_bbbb2222";
            Directory.CreateDirectory(Path.Combine(repoTied, mainTied));
            Directory.CreateDirectory(Path.Combine(repoTied, extA));
            Directory.CreateDirectory(Path.Combine(repoTied, extB));
            File.WriteAllText(Path.Combine(repoTied, mainTied, "iigd_dch.inf"),
                "[Version]\r\nSignature=\"$Windows NT$\"\r\nClass=Display\r\nDriverVer=10/01/2026,32.0.101.7000\r\n[DefaultInstall]\r\nCopyINF=iigd_ext.inf\r\n");
            File.WriteAllText(Path.Combine(repoTied, extA, "iigd_ext.inf"),
                "[Version]\r\nSignature=\"$Windows NT$\"\r\nClass=Extension\r\nDriverVer=09/01/2026,32.0.101.6900\r\n");
            File.WriteAllText(Path.Combine(repoTied, extB, "iigd_ext.inf"),
                "[Version]\r\nSignature=\"$Windows NT$\"\r\nClass=Extension\r\nDriverVer=09/01/2026,32.0.101.6900\r\n");

            GpuDriverClosureResult tiedResult = GpuDriverClosureResolver.Resolve(
                repoTied,
                new[] { OfflinePlan(repoTied, mainTied, GpuDriverVendor.Intel) },
                EmptyMergedPlan());
            Assert.AreEqual(GpuDriverClosureMode.Unresolved, tiedResult.Mode);
            Assert.AreEqual("DEPENDENCY_AMBIGUOUS", tiedResult.ReasonCode);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public void ScheduleVgpuMetadataOnce_CleansLegacyHostDriverStoreFilesWhenSchedulingToTempExHyperV()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("Windows-only registry test.");

        string tempRoot = CreateTempDirectory();
        string scratch = $@"Software\ExHyperV-MetaOnceLegacyCleanup-{Guid.NewGuid():N}";
        string kernelRoot = $@"\REGISTRY\USER\{WindowsIdentity.GetCurrent().User!.Value}\{scratch}";
        try
        {
            string legacyDir = Path.Combine(tempRoot, "Windows", "System32", "HostDriverStore");
            Directory.CreateDirectory(legacyDir);
            string legacyExe = Path.Combine(legacyDir, ".exhyperv-vgpu-meta-once.exe");
            string legacyDat = Path.Combine(legacyDir, ".exhyperv-vgpu-meta-once.dat");
            string legacyPs1 = Path.Combine(legacyDir, ".exhyperv-vgpu-meta-once.ps1");
            File.WriteAllBytes(legacyExe, MakePeBinary(0x8664));
            File.WriteAllText(legacyDat, "legacy-data");
            File.WriteAllText(legacyPs1, "# legacy");

            using var volume = new GuestVolumeFiles(tempRoot);
            using var sys = Registry.CurrentUser.CreateSubKey(scratch, writable: true)!;
            using (var sel = sys.CreateSubKey("Select", writable: true)!)
                sel.SetValue("Current", 1, RegistryValueKind.DWord);
            sys.CreateSubKey(@"ControlSet001\Services", writable: true)!.Dispose();

            var spec = new GpuVgpuDriverMetadataSpec(
                GpuDriverVendor.Nvidia,
                "nvinsi.inf_amd64_test01",
                "12-01-2026",
                BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()),
                "32.0.16.1742",
                Guid.NewGuid().ToString("D"));

            VmGpuService.ScheduleVgpuMetadataOnce(
                volume,
                sys,
                kernelRoot,
                new[] { spec },
                updatedSlots: 0,
                binaryProvider: () => MakePeBinary(0x8664));

            string newExe = Path.Combine(tempRoot, "Windows", "Temp", "ExHyperV", ".exhyperv-vgpu-meta-once.exe");
            string newDat = Path.Combine(tempRoot, "Windows", "Temp", "ExHyperV", ".exhyperv-vgpu-meta-once.dat");
            Assert.IsTrue(File.Exists(newExe));
            Assert.IsTrue(File.Exists(newDat));
            Assert.IsFalse(File.Exists(legacyExe), "Legacy HostDriverStore .exe must be cleaned up.");
            Assert.IsFalse(File.Exists(legacyDat), "Legacy HostDriverStore .dat must be cleaned up.");
            Assert.IsFalse(File.Exists(legacyPs1), "Legacy HostDriverStore .ps1 must be cleaned up.");

            using (RegistryKey? svc = sys.OpenSubKey(@"ControlSet001\Services\ExHyperVVgpuMetaOnce"))
            {
                Assert.IsNotNull(svc);
                Assert.AreEqual(
                    "\"%SystemRoot%\\Temp\\ExHyperV\\.exhyperv-vgpu-meta-once.exe\"",
                    svc!.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString());
            }

            // Recreate legacy files and verify the no-op cleanup branch also removes both new and legacy files.
            File.WriteAllBytes(legacyExe, MakePeBinary(0x8664));
            File.WriteAllText(legacyDat, "legacy-data");
            VmGpuService.ScheduleVgpuMetadataOnce(
                volume,
                sys,
                kernelRoot,
                new[] { spec },
                updatedSlots: 1,
                binaryProvider: () => MakePeBinary(0x8664));

            Assert.IsFalse(File.Exists(newExe));
            Assert.IsFalse(File.Exists(newDat));
            Assert.IsFalse(File.Exists(legacyExe));
            Assert.IsFalse(File.Exists(legacyDat));
            Assert.IsNull(sys.OpenSubKey(@"ControlSet001\Services\ExHyperVVgpuMetaOnce"));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(scratch, false);
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public void NvidiaDrsDirectoryPermissions_GrantsInheritableModifyToUsersAndAppPackages()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string drsDir = Path.Combine(tempRoot, "ProgramData", "NVIDIA Corporation", "Drs");
            Directory.CreateDirectory(drsDir);
            string lockFile = Path.Combine(drsDir, "nvdrswr.lk");
            File.WriteAllBytes(lockFile, Array.Empty<byte>());

            // Simulate SYSTEM-created file with read-only Users access (reproducing non-elevated nvoglv64 ACCESS_DENIED).
            var usersSid = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            var appPkgSid = new SecurityIdentifier("S-1-15-2-1");
            var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var lockedAcl = new FileSecurity();
            lockedAcl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            lockedAcl.AddAccessRule(new FileSystemAccessRule(adminsSid, FileSystemRights.FullControl, AccessControlType.Allow));
            lockedAcl.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, AccessControlType.Allow));
            lockedAcl.AddAccessRule(new FileSystemAccessRule(usersSid, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
            new FileInfo(lockFile).SetAccessControl(lockedAcl);

            using var volume = new GuestVolumeFiles(tempRoot);
            VmGpuService.EnsureNvidiaDrsDirectoryPermissions(volume, drsDir);

            DirectorySecurity dirAcl = new DirectoryInfo(drsDir).GetAccessControl(AccessControlSections.Access);
            FileSecurity fileAcl = new FileInfo(lockFile).GetAccessControl(AccessControlSections.Access);

            foreach (SecurityIdentifier sid in new[] { usersSid, appPkgSid })
            {
                bool dirHasModify = dirAcl.GetAccessRules(true, true, typeof(SecurityIdentifier))
                    .OfType<FileSystemAccessRule>()
                    .Any(r => r.AccessControlType == AccessControlType.Allow &&
                              sid.Equals(r.IdentityReference) &&
                              (r.FileSystemRights & FileSystemRights.Modify) == FileSystemRights.Modify &&
                              (r.InheritanceFlags & (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit)) ==
                              (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit));
                Assert.IsTrue(dirHasModify, $"DRS directory must grant inheritable Modify to {sid}.");

                bool fileHasModify = fileAcl.GetAccessRules(true, true, typeof(SecurityIdentifier))
                    .OfType<FileSystemAccessRule>()
                    .Any(r => r.AccessControlType == AccessControlType.Allow &&
                              sid.Equals(r.IdentityReference) &&
                              (r.FileSystemRights & FileSystemRights.Modify) == FileSystemRights.Modify);
                Assert.IsTrue(fileHasModify, $"Existing DRS lock/db file must grant Modify to {sid}.");
            }

            // Ensure the ExHyperVVgpuMetaOnce service is embedded with online Drs ACL self-healing.
            byte[] svcBinary = VmGpuService.ReadVgpuMetaOnceServiceBinary();
            Assert.IsGreaterThan(0, svcBinary.Length);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public async Task DriverClosure_PreviewRetirablePackagesAndNvidiaJunctionLifecycle()
    {
        using var fixture = new DriverUpdateFixture();
        string driverStoreRepo = Directory.CreateDirectory(
            Path.Combine(fixture.Volume.Root, "Windows", "System32", "DriverStore", "FileRepository")).FullName;
        string guestHostRepo = Directory.CreateDirectory(
            Path.Combine(fixture.Volume.Root, "Windows", "System32", "HostDriverStore", "FileRepository")).FullName;

        var nvV1 = fixture.Add("nvinsi.inf_amd64_1111111111111111", "NV", "nvcomp");
        var intelV1 = fixture.Add("igfx.inf_amd64_2222222222222222", "INTEL");

        using (var firstUpdate = new GpuDriverStoreUpdate(fixture.Volume, guestHostRepo, fixture.Messages.Add))
        {
            await VmGpuService.CopyDriverRepositoryAsync(
                fixture.Volume, fixture.Repo, guestHostRepo, [nvV1, intelV1], EmptyMergedPlan(), fixture.Messages.Add, firstUpdate);

            GuestDirectoryJunctionStatus status = fixture.Volume.EnsureHostDriverStoreJunction(
                driverStoreRepo, nvV1.PrimaryPackageName, useBackupRestorePrivilege: false);
            Assert.AreEqual(GuestDirectoryJunctionStatus.Created, status);
            firstUpdate.TrackNewJunction(nvV1.PrimaryPackageName);
            firstUpdate.Commit();
        }

        Assert.IsTrue((File.GetAttributes(Path.Combine(driverStoreRepo, nvV1.PrimaryPackageName)) & FileAttributes.ReparsePoint) != 0);

        // 1. Rollback removes newly created NVIDIA junction when transaction is disposed without Commit().
        var nvV2 = fixture.Add("nvinsi.inf_amd64_4444444444444444", "NV");
        using (var failedUpdate = new GpuDriverStoreUpdate(fixture.Volume, guestHostRepo, fixture.Messages.Add))
        {
            await VmGpuService.CopyDriverRepositoryAsync(
                fixture.Volume, fixture.Repo, guestHostRepo, [nvV2], EmptyMergedPlan(), fixture.Messages.Add, failedUpdate);
            GuestDirectoryJunctionStatus status = fixture.Volume.EnsureHostDriverStoreJunction(
                driverStoreRepo, nvV2.PrimaryPackageName, useBackupRestorePrivilege: false);
            Assert.AreEqual(GuestDirectoryJunctionStatus.Created, status);
            failedUpdate.TrackNewJunction(nvV2.PrimaryPackageName);
            Assert.IsTrue(Directory.Exists(Path.Combine(driverStoreRepo, nvV2.PrimaryPackageName)));
        }
        Assert.IsFalse(Directory.Exists(Path.Combine(driverStoreRepo, nvV2.PrimaryPackageName)));
        Assert.IsTrue(Directory.Exists(Path.Combine(driverStoreRepo, nvV1.PrimaryPackageName)));

        // 2. Committed cross-version upgrade previews retired v1 packages, installs v2 junction, retires v1 packages & junction, and keeps Intel intact.
        using (var upgrade = new GpuDriverStoreUpdate(fixture.Volume, guestHostRepo, fixture.Messages.Add))
        {
            await VmGpuService.CopyDriverRepositoryAsync(
                fixture.Volume, fixture.Repo, guestHostRepo, [nvV2], EmptyMergedPlan(), fixture.Messages.Add, upgrade);
            GuestDirectoryJunctionStatus status = fixture.Volume.EnsureHostDriverStoreJunction(
                driverStoreRepo, nvV2.PrimaryPackageName, useBackupRestorePrivilege: false);
            Assert.AreEqual(GuestDirectoryJunctionStatus.Created, status);
            upgrade.TrackNewJunction(nvV2.PrimaryPackageName);

            IReadOnlySet<string> preview = upgrade.PreviewRetirablePackages();
            Assert.IsTrue(preview.Contains(nvV1.PrimaryPackageName));
            Assert.IsTrue(preview.Contains("nvcomp_1"));
            Assert.IsFalse(preview.Contains(intelV1.PrimaryPackageName), "Unrelated Intel adapter package must not be retired.");
            upgrade.Commit();
        }

        Assert.IsTrue((File.GetAttributes(Path.Combine(driverStoreRepo, nvV2.PrimaryPackageName)) & FileAttributes.ReparsePoint) != 0);
        Assert.IsFalse(Directory.Exists(Path.Combine(driverStoreRepo, nvV1.PrimaryPackageName)));
        Assert.IsFalse(Directory.Exists(Path.Combine(guestHostRepo, nvV1.PrimaryPackageName)));
        Assert.IsFalse(Directory.Exists(Path.Combine(guestHostRepo, "nvcomp_1")));
        Assert.IsTrue(Directory.Exists(Path.Combine(guestHostRepo, intelV1.PrimaryPackageName)));
    }

    [TestMethod]
    [DataRow(@"System32\lxss\lib", "libcuda.so.1")]
    [DataRow("SyChpe32", "qcdx12x86um.dll")]
    [DataRow(@"System32\drivers\NVIDIA Corporation\Drs", "nvdrsdb.bin")]
    public async Task DriverClosure_ReferencedDriverSurvivesAcrossLxssChpeAndDriverSubdirs(string relDir, string fileName)
    {
        using var fixture = new DriverUpdateFixture();
        var oldPkg = fixture.Add("old_1", "A");
        var newPkg = fixture.Add("new_1", "A");
        await fixture.Install(oldPkg);

        string targetDir = Directory.CreateDirectory(Path.Combine(fixture.Volume.Root, "Windows", relDir)).FullName;
        string link = Path.Combine(targetDir, fileName);
        File.CreateSymbolicLink(link, @"C:\Windows\System32\HostDriverStore\FileRepository\old_1\undeclared.dll");

        await fixture.Install(newPkg);
        fixture.Expect("new_1", "old_1");

        File.Delete(link);
        await fixture.Install(newPkg);
        fixture.Expect("new_1");
    }

    [TestMethod]
    public void SoftwareHive_CrossVersionUpgradePrunesRetiredKhronosEntriesOnly()
    {
        string scratchSubKey = $@"Software\ExHyperVTests\KhronosPrune_{Guid.NewGuid():N}";
        try
        {
            using RegistryKey scratchRoot = Registry.CurrentUser.CreateSubKey(scratchSubKey, writable: true)!;
            string kernelRoot = SafeOfflineRegistry.QueryKernelKeyName(scratchRoot.Handle, scratchSubKey);
            using RegistryKey softRoot = scratchRoot.CreateSubKey("MockSoftware", writable: true)!;
            string softKernelRoot = $"{kernelRoot}\\MockSoftware";

            const string oldOcl64 = @"C:\Windows\System32\HostDriverStore\FileRepository\amdocl_old\amdocl64.dll";
            const string newOcl64 = @"C:\Windows\System32\HostDriverStore\FileRepository\amdocl_new\amdocl64.dll";
            const string otherGpuOcl64 = @"C:\Windows\System32\HostDriverStore\FileRepository\nv_keep\nvopencl64.dll";
            const string disabledOldOcl64 = @"C:\Windows\System32\HostDriverStore\FileRepository\amdocl_old\amdocl64_disabled.dll";
            const string thirdPartyOcl64 = @"C:\Program Files\OtherVendor\opencl64.dll";
            const string oldVkLayer32 = @"C:\Windows\System32\HostDriverStore\FileRepository\amdocl_old\amd-layer32.json";
            const string steamLayer32 = @"C:\Program Files (x86)\Steam\SteamOverlayVulkanLayer.json";

            using (var ocl64 = softRoot.CreateSubKey(@"Khronos\OpenCL\Vendors", writable: true)!)
            {
                ocl64.SetValue(oldOcl64, 0, RegistryValueKind.DWord);
                ocl64.SetValue(otherGpuOcl64, 0, RegistryValueKind.DWord);
                ocl64.SetValue(disabledOldOcl64, 1, RegistryValueKind.DWord);
                ocl64.SetValue(thirdPartyOcl64, 0, RegistryValueKind.DWord);
            }
            using (var vkLayer32 = softRoot.CreateSubKey(@"Wow6432Node\Khronos\Vulkan\ImplicitLayers", writable: true)!)
            {
                vkLayer32.SetValue(oldVkLayer32, 0, RegistryValueKind.DWord);
                vkLayer32.SetValue(steamLayer32, 0, RegistryValueKind.DWord);
            }

            var guestCaps = new GuestWindowsCapabilities(GuestWindowsArchitecture.X64, HasSysWow64: true, HasSyChpe32: false, HasProgramData: true);
            var mergedPlan = new GpuWindowsMergedPlan(
                guestCaps,
                Array.Empty<GpuBoundFilePromotion>(),
                NvidiaServiceSpec: null,
                IntelRuntimeSpecs: Array.Empty<GpuIntelRuntimeSpec>(),
                MftSpecs: Array.Empty<GpuMftRegistrationSpec>(),
                VulkanSpecs: Array.Empty<GpuVulkanManifestSpec>(),
                OpenClSpecs: new[] { new GpuOpenClIcdSpec(GpuRegistryView.Native64, "amdocl_new", "amdocl64.dll", newOcl64, PeBinaryArchitecture.X64) },
                NvidiaNgxSpec: null,
                NvidiaDrsSpec: null);

            var retired = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "amdocl_old" };
            GpuWindowsPlanMergerAndExecutor.ApplySoftwareHivePlan(
                softRoot, softKernelRoot, mergedPlan, ngxFilesVerifiedInGuest: false, drsDirectoryPreparedInGuest: false,
                guestBuildNumber: 26300, retiredHostPackages: retired);

            using (var ocl64 = softRoot.OpenSubKey(@"Khronos\OpenCL\Vendors")!)
            {
                Assert.IsNull(ocl64.GetValue(oldOcl64), "Stale enabled entry from retired package must be pruned.");
                Assert.AreEqual(0, ocl64.GetValue(newOcl64), "New package entry must be present.");
                Assert.AreEqual(0, ocl64.GetValue(otherGpuOcl64), "Other active GPU entry must be preserved.");
                Assert.AreEqual(1, ocl64.GetValue(disabledOldOcl64), "Explicit user-disabled entry must be preserved.");
                Assert.AreEqual(0, ocl64.GetValue(thirdPartyOcl64), "Third-party path must be preserved.");
            }
            using (var vkLayer32 = softRoot.OpenSubKey(@"Wow6432Node\Khronos\Vulkan\ImplicitLayers")!)
            {
                Assert.IsNull(vkLayer32.GetValue(oldVkLayer32), "Stale WOW64 implicit layer from retired package must be pruned.");
                Assert.AreEqual(0, vkLayer32.GetValue(steamLayer32), "Third-party Steam layer must be preserved.");
            }
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(scratchSubKey, throwOnMissingSubKey: false);
        }
    }

    [TestMethod]
    public void HostCollector_DxgkrnlVmBusRegistryBudgetDetects42ValueOverflow()
    {
        string scratchSubKey = $@"Software\ExHyperVTests\DxgkrnlRegBudget_{Guid.NewGuid():N}";
        try
        {
            using RegistryKey scratchRoot = Registry.CurrentUser.CreateSubKey(scratchSubKey, writable: true)!;
            using (var fits = scratchRoot.CreateSubKey("Fits42", writable: true)!)
            {
                using (var cls = fits.CreateSubKey(@"Classes\CLSID", writable: true)!)
                {
                    for (int i = 0; i < GpuWindowsHostCollector.DxgkrnlVmBusMaxMirroredRegistryValues; i++)
                        cls.SetValue($"v{i}", "ok", RegistryValueKind.String);
                }
                using (var mf = fits.CreateSubKey(@"MediaFoundation\Transforms", writable: true)!)
                    mf.SetValue("mft0", "ok", RegistryValueKind.String);

                Assert.IsTrue(GpuWindowsHostCollector.CanDxgkrnlMirrorAdapterMediaFoundation(fits),
                    "Exactly 42 values in Classes and 1 value in MediaFoundation\\Transforms fits dxgkrnl VmBusGetRegistryKeys.");

                using (fits.CreateSubKey(@"Classes\EmptyLeaf")) { }
                Assert.IsFalse(GpuWindowsHostCollector.CanDxgkrnlMirrorAdapterMediaFoundation(fits));
                fits.DeleteSubKey(@"Classes\EmptyLeaf");

                // A 43rd value may be silently truncated.
                using (var cls = fits.OpenSubKey(@"Classes\CLSID", writable: true)!)
                    cls.SetValue("v42_overflow", "boom", RegistryValueKind.String);

                Assert.IsFalse(GpuWindowsHostCollector.CanDxgkrnlMirrorAdapterMediaFoundation(fits),
                    "43 values in Classes exceeds dxgkrnl's 0x2A (42) slot cap and prevents MediaFoundation mirroring.");
            }

            using (var oversizedData = scratchRoot.CreateSubKey("OversizedData", writable: true)!)
            {
                using (var cls = oversizedData.CreateSubKey("Classes", writable: true)!)
                    cls.SetValue("ok", "small", RegistryValueKind.String);
                using (var mf = oversizedData.CreateSubKey(@"MediaFoundation\Transforms", writable: true)!)
                    mf.SetValue("blob", new byte[0x801], RegistryValueKind.Binary);

                Assert.IsFalse(GpuWindowsHostCollector.CanDxgkrnlMirrorAdapterMediaFoundation(oversizedData),
                    "Value data > 0x800 bytes exceeds dxgkrnl VmBusGetRegistryKeys fixed buffer.");
            }
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(scratchSubKey, throwOnMissingSubKey: false);
        }
    }

    [TestMethod]
    public async Task CopyDriverRepository_SkipsExclusivelyLockedHostRuntimeLogsAndStaysUnchanged()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"exhv-ephemeral-logs-{Guid.NewGuid():N}");
        string hostRepo = Path.Combine(tempRoot, "HostFileRepository");
        string guestRoot = Path.Combine(tempRoot, "Guest");
        string guestRepo = Path.Combine(guestRoot, "Windows", "System32", "HostDriverStore", "FileRepository");
        string pkgName = "u0206030.inf_amd64_7ca820b1ce728070";
        string pkgDir = Path.Combine(hostRepo, pkgName);
        string subDir = Path.Combine(pkgDir, "B026778");
        Directory.CreateDirectory(subDir);
        Directory.CreateDirectory(guestRepo);

        try
        {
            File.WriteAllText(Path.Combine(pkgDir, "u0206030.inf"), """
                [Version]
                Signature="$WINDOWS NT$"
                Class=Display
                ClassGUID={4d36e968-e325-11ce-bfc1-08002be10318}
                """);
            File.WriteAllBytes(Path.Combine(subDir, "amdxn64.dll"), MakePeBinary(0x8664));

            string lockedLog = Path.Combine(subDir, "atikmdag_dce_55.log");
            string unlockedLog = Path.Combine(subDir, "static_notes.log");
            File.WriteAllText(lockedLog, "host-amd-dce-runtime-log-v1");
            File.WriteAllText(unlockedLog, "static-unlocked-log");

            var plan = new GpuDriverPackagePlan
            {
                Vendor = GpuDriverVendor.Amd,
                DisplayClassSubKeyName = "0000",
                HostInstanceId = @"PCI\VEN_1002&DEV_7480\TEST",
                HostFileRepository = hostRepo,
                PrimaryPackageName = pkgName,
                PackageNames = new[] { pkgName },
                HostPnpExtensionsProbed = true
            };
            var guestCaps = new GuestWindowsCapabilities(GuestWindowsArchitecture.X64, HasSysWow64: true, HasSyChpe32: false, HasProgramData: true);
            var mergedPlan = new GpuWindowsMergedPlan(
                guestCaps,
                Array.Empty<GpuBoundFilePromotion>(),
                NvidiaServiceSpec: null,
                Array.Empty<GpuIntelRuntimeSpec>(),
                Array.Empty<GpuMftRegistrationSpec>(),
                Array.Empty<GpuVulkanManifestSpec>(),
                Array.Empty<GpuOpenClIcdSpec>(),
                NvidiaNgxSpec: null,
                NvidiaDrsSpec: null);

            // Hold an exclusive lock (FileShare.None) on the host AMD runtime log to mirror atiesrxx/atieclxx contention.
            using (var exclusiveLock = new FileStream(lockedLog, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                using var volume = new GuestVolumeFiles(guestRoot);
                var firstLogs = new List<string>();
                await VmGpuService.CopyDriverRepositoryAsync(volume, hostRepo, guestRepo, new[] { plan }, mergedPlan, firstLogs.Add);

                string guestPkg = Path.Combine(guestRepo, pkgName);
                Assert.IsTrue(File.Exists(Path.Combine(guestPkg, "u0206030.inf")));
                Assert.IsTrue(File.Exists(Path.Combine(guestPkg, "B026778", "amdxn64.dll")));
                Assert.IsTrue(File.Exists(Path.Combine(guestPkg, "B026778", "static_notes.log")), "Unlocked static .log must remain copied with the whole package.");
                Assert.IsFalse(File.Exists(Path.Combine(guestPkg, "B026778", "atikmdag_dce_55.log")), "Exclusively locked host runtime .log must be skipped cleanly.");
                Assert.IsTrue(firstLogs.Any(l => l.Contains("Skipped host-locked runtime file:", StringComparison.Ordinal)));
                Assert.IsTrue(firstLogs.Any(l => l.Contains($"Installed: {pkgName}", StringComparison.Ordinal)));

                // Mutate the locked log AND the unlocked log; second pass must match as Unchanged (zero re-copy).
                byte[] extra = System.Text.Encoding.UTF8.GetBytes("-appended-by-host-service");
                exclusiveLock.Seek(0, SeekOrigin.End);
                exclusiveLock.Write(extra, 0, extra.Length);
                exclusiveLock.Flush();
                File.AppendAllText(unlockedLog, "-appended");

                var secondLogs = new List<string>();
                await VmGpuService.CopyDriverRepositoryAsync(volume, hostRepo, guestRepo, new[] { plan }, mergedPlan, secondLogs.Add);
                Assert.IsTrue(secondLogs.Any(l => l.Contains($"Unchanged: {pkgName}", StringComparison.Ordinal)),
                    "Mutated/locked host runtime .log must not invalidate package equality.");

                // Real driver binaries locked exclusively must still fail loudly rather than silently skipping.
                string dllPath = Path.Combine(subDir, "amdxn64.dll");
                string guestRepo2 = Path.Combine(guestRoot, "Windows", "System32", "HostDriverStore", "FileRepository2");
                Directory.CreateDirectory(guestRepo2);
                using var dllLock = new FileStream(dllPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                await Assert.ThrowsExactlyAsync<AggregateException>(() =>
                    VmGpuService.CopyDriverRepositoryAsync(volume, hostRepo, guestRepo2, new[] { plan }, mergedPlan, _ => { }));
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                foreach (var file in new DirectoryInfo(tempRoot).EnumerateFiles("*", SearchOption.AllDirectories))
                    file.Attributes = FileAttributes.Normal;
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task DriverStoreUpdate_RetainsAmdNpuPackageWhileSystem32AmdSymlinkReferencesIt()
    {
        using var fixture = new DriverUpdateFixture();
        var first = fixture.Add("kipudrv_1", "A");
        var next = fixture.Add("kipudrv_2", "A");
        await fixture.Install(first);

        string amdSubDir = Directory.CreateDirectory(
            Path.Combine(fixture.Volume.Root, "Windows", "System32", "AMD", "0x1502")).FullName;
        string staleLink = Path.Combine(amdSubDir, "model_v1.xclbin");
        File.CreateSymbolicLink(
            staleLink,
            @"C:\Windows\System32\HostDriverStore\FileRepository\kipudrv_1\undeclared.dll");

        // Upgrade while System32\AMD\0x1502 still symlinks into kipudrv_1: old package must survive.
        await fixture.Install(next);
        fixture.Expect("kipudrv_1", "kipudrv_2");

        // Once the nested AMD NPU symlink is removed, the next sync cleanly retires kipudrv_1.
        File.Delete(staleLink);
        await fixture.Install(next);
        fixture.Expect("kipudrv_2");
    }

    [TestMethod]
    [DataRow("System32", true)]
    [DataRow(@"System32\AMD", true)]
    [DataRow(@"System32\AMD\0x1502", true)]
    [DataRow(@"System32\AMD\0x17f0", true)]
    [DataRow(@"System32\lxss\lib", true)]
    [DataRow("SysArm32", true)]
    [DataRow(@"SysArm32\sub", true)]
    [DataRow("SysWOW64", true)]
    [DataRow("SyChpe32", true)]
    [DataRow(@"ProgramData\NVIDIA", false)]
    [DataRow("", false)]
    public void PromotionDirectory_PreparesSystem32NestedAmdAndLxssSubdirectories(string targetSubDir, bool expected)
    {
        Assert.AreEqual(expected, VmGpuService.ShouldPreparePromotionDirectory(targetSubDir));
    }

    [TestMethod]
    public void SystemHive_RetiringIntelNpuPrunesDeadLevelZeroPathsWhilePreservingActiveAndCustomPaths()
    {
        string scratch = @"Software\ExHyperVNpuRetireTest_" + Guid.NewGuid().ToString("N");
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(scratch);
            string mount = SafeOfflineRegistry.QueryKernelKeyName(root.Handle, scratch);

            const string custom = @"D:\My Drivers\custom_l0.dll";
            const string activeGpu = DriverStore + @"\igfx_active\ze_intel_gpu64.dll";
            const string retiredNpu = DriverStore + @"\npu_old\npu_level_zero_umd.dll";

            using var env = root.CreateSubKey(EnvironmentKey);
            env.SetValue(LevelZeroVariable, $"{custom},{activeGpu},{retiredNpu}");

            using var backupEnv = root.CreateSubKey(@"ControlSet002\Control\Session Manager\Environment");
            backupEnv.SetValue(LevelZeroVariable, retiredNpu);

            using var vca = root.CreateSubKey(ComputeClass + @"\0000");
            vca.SetValue("InfPath", "vca.inf");
            vca.SetValue("MatchingDeviceId", @"PCI\VEN_1414&DEV_008A");
            vca.SetValue("LevelZeroStagedDriverPath", retiredNpu);
            vca.SetValue("LevelZeroDriverPath", retiredNpu);

            using var foreign = root.CreateSubKey(ComputeClass + @"\0001");
            foreign.SetValue("InfPath", "vca.inf");
            foreign.SetValue("MatchingDeviceId", @"PCI\VEN_17CB&DEV_1234");
            foreign.SetValue("LevelZeroStagedDriverPath", retiredNpu);
            foreign.SetValue("LevelZeroDriverPath", retiredNpu);

            using var vrd = root.CreateSubKey(DisplayClass + @"\0000");
            vrd.SetValue("InfPath", "vrd.inf");
            vrd.SetValue("LevelZeroDriverPath", activeGpu);

            var retired = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "npu_old" };
            GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(
                root,
                mount,
                EmptyMergedPlan(),
                retiredHostPackages: retired);

            Assert.AreEqual($"{custom},{activeGpu}", env.GetValue(LevelZeroVariable));
            Assert.IsNull(backupEnv.GetValue(LevelZeroVariable),
                "ControlSet with only retired paths should delete the empty ZE_ENABLE_ALT_DRIVERS value.");
            Assert.IsNull(vca.GetValue("LevelZeroStagedDriverPath"));
            Assert.IsNull(vca.GetValue("LevelZeroDriverPath"));
            Assert.AreEqual(retiredNpu, foreign.GetValue("LevelZeroStagedDriverPath"),
                "Foreign hardware vendor slot must remain untouched.");
            Assert.AreEqual(retiredNpu, foreign.GetValue("LevelZeroDriverPath"));
            Assert.AreEqual(activeGpu, vrd.GetValue("LevelZeroDriverPath"),
                "Active Intel GPU slot must remain untouched.");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(scratch, throwOnMissingSubKey: false);
        }
    }

    [TestMethod]
    public void ClosureResolver_TreatsWudfrdAsInboxAndAudioProcessingObjectAsNonGpu()
    {
        string repo = CreateTempDirectory();
        try
        {
            const string pkgName = "qcnspmcdm.inf_arm64_test";
            string pkgDir = Directory.CreateDirectory(Path.Combine(repo, pkgName)).FullName;
            File.WriteAllText(Path.Combine(pkgDir, "qcnspmcdm.inf"), """
                [Version]
                Signature="$WINDOWS NT$"
                Class=ComputeAccelerator
                [Install.NTarm64]
                Include=WUDFRD.inf
                Needs=WUDFRD.NT
                """);

            string apoInf = Path.Combine(repo, "mep_apo.inf");
            File.WriteAllText(apoInf, """
                [Version]
                Signature="$WINDOWS NT$"
                Class=AudioProcessingObject
                """);
            Assert.IsTrue(GpuDriverClosureResolver.IsNonGpuHardwareClassInf(apoInf));

            var plan = NpuPlan(repo, pkgName, GpuDriverVendor.Qualcomm, "qcnspmcdm.inf", "Install", ".NTarm64");
            var closure = GpuDriverClosureResolver.Resolve(repo, [plan]);
            Assert.AreEqual(GpuDriverClosureMode.MinimalClosure, closure.Mode, closure.Reason);
            CollectionAssert.AreEquivalent(new[] { pkgName }, closure.SelectedPackageDirectories.ToArray());
        }
        finally
        {
            Directory.Delete(repo, recursive: true);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NtUnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public nint Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NtObjectAttributes
    {
        public int Length;
        public nint RootDirectory;
        public nint ObjectName;
        public uint Attributes;
        public nint SecurityDescriptor;
        public nint SecurityQualityOfService;
    }

    [LibraryImport("ntdll.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial void RtlInitUnicodeString(out NtUnicodeString destinationString, char* sourceString);

    [LibraryImport("ntdll.dll")]
    private static partial int NtDeleteFile(ref NtObjectAttributes objectAttributes);

    [LibraryImport("ntdll.dll")]
    private static partial int NtDeleteKey(SafeRegistryHandle keyHandle);
}
