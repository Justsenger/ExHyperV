using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static ExHyperV.Core.Tests.InstallMediaTests;

namespace ExHyperV.Core.Tests;

[TestClass, TestCategory("Regression")]
public sealed class UtilityMediaTests
{
    private static byte[] Image(bool pe, string? name = null, string? flags = null,
        string? edition = null, string language = "en-US")
    {
        name ??= pe ? "Microsoft Windows PE (arm64)" : "winvos_install";
        flags ??= pe ? "WindowsPE" : "winvos_install";
        edition ??= pe ? "WindowsPE" : "WinVOS";
        string xml = $"<WIM><IMAGE INDEX='1'><NAME>{name}</NAME><FLAGS>{flags}</FLAGS><WINDOWS>" +
            $"<ARCH>12</ARCH><EDITIONID>{edition}</EDITIONID><INSTALLATIONTYPE>{(pe ? "WindowsPE" : "Client")}</INSTALLATIONTYPE>" +
            $"<VERSION><MAJOR>10</MAJOR><MINOR>0</MINOR><BUILD>26100</BUILD><SPBUILD>9549</SPBUILD></VERSION>" +
            $"<LANGUAGES><LANGUAGE>{language}</LANGUAGE></LANGUAGES></WINDOWS></IMAGE></WIM>";
        return Wim(pe, xml, 1);
    }

    private static Dictionary<string, byte[]> PeFiles(int machine = 0xaa64)
    {
        byte[] efi = new byte[288];
        W16(efi, 0, 0x5a4d); W32(efi, 60, 128);
        W32(efi, 128, 0x4550); W16(efi, 132, machine); W16(efi, 148, 112);
        W16(efi, 152, 0x20b); W16(efi, 220, 10);
        return new() { ["sources/boot.wim"] = Image(true), ["efi/boot/bootaa64.efi"] = efi };
    }

    // Model a complete optical directory so missing images, additional payloads and presets
    // reach the same directory readers and gates as the native file probe.
    private static byte[] Disc(Dictionary<string, byte[]> files, byte? platform = null)
    {
        byte[] iso = Iso(false);
        Array.Clear(iso, 20 * Sector, iso.Length - 20 * Sector);
        var nextEntry = new Dictionary<string, int> { [""] = 20 * Sector };
        int nextSector = 22;
        foreach (var file in files)
        {
            string parent = "";
            foreach (string folder in file.Key.Split('/')[..^1])
            {
                string path = parent + folder + "/";
                if (!nextEntry.ContainsKey(path))
                {
                    Add(parent, folder, nextSector, Sector, 2);
                    nextEntry[path] = nextSector++ * Sector;
                }
                parent = path;
            }
            Add(parent, file.Key.Split('/')[^1] + ";1", nextSector, file.Value.Length, 0);
            file.Value.CopyTo(iso, nextSector * Sector);
            nextSector += (file.Value.Length + Sector - 1) / Sector;
        }
        if (platform is { } bootPlatform)
        {
            const int descriptor = 17 * Sector, catalog = 40 * Sector, esp = 41 * Sector;
            iso.AsSpan(descriptor, Sector).CopyTo(iso.AsSpan(descriptor + Sector));
            iso[descriptor] = 0; iso[descriptor + 6] = 1;
            "EL TORITO SPECIFICATION"u8.CopyTo(iso.AsSpan(descriptor + 7));
            W32(iso, descriptor + 71, 40);
            iso[catalog] = 1; iso[catalog + 1] = bootPlatform;
            W16(iso, catalog + 30, 0xaa55);
            W16(iso, catalog + 28, -(1 + (bootPlatform << 8) + 0xaa55));
            iso[catalog + 32] = 0x88; W16(iso, catalog + 38, 8); W32(iso, catalog + 40, 41);
            iso[esp] = 0xeb; W16(iso, esp + 11, 512); iso[esp + 13] = 1; W16(iso, esp + 14, 1);
            iso[esp + 16] = 1; W16(iso, esp + 17, 16); W16(iso, esp + 19, 8); W16(iso, esp + 22, 1);
            W16(iso, esp + 510, 0xaa55);
        }
        return iso;

        void Add(string parent, string name, int sector, int length, byte flags)
        {
            int p = nextEntry[parent];
            byte[] label = Encoding.ASCII.GetBytes(name);
            int size = (34 + label.Length) & ~1;
            iso[p] = (byte)size; W32(iso, p + 2, sector); W32(iso, p + 10, length);
            BinaryPrimitives.WriteInt32BigEndian(iso.AsSpan(p + 6), sector);
            BinaryPrimitives.WriteInt32BigEndian(iso.AsSpan(p + 14), length);
            iso[p + 25] = flags; iso[p + 28] = iso[p + 31] = 1; iso[p + 32] = (byte)label.Length;
            label.CopyTo(iso, p + 33);
            nextEntry[parent] += size;
        }
    }

    private static WindowsInstallMediaProbe Probe(byte[] iso, int generation = 2)
        => WindowsInstallationMedia.Probe(new MemoryStream(iso, false), generation, Architecture.Arm64, default);

    [TestMethod, DataRow(true), DataRow(false)]
    public void RecognizedUtilityReportsWimMetadataWithoutInstallOptions(bool pe)
    {
        var files = pe ? PeFiles() : new() { ["ValidationOS.wim"] = Image(false) };
        var iso = Disc(files, pe ? (byte)0xef : null);
        var p = Probe(iso);
        Assert.IsFalse(p.IsSupported);
        Assert.AreEqual(pe ? "MissingInstallImage" : "MissingBootImage", p.UnsupportedReason);
        Assert.AreEqual(0, p.Editions.Count); Assert.AreEqual(0, p.X64PreviewEditions.Count);
        var details = p.UtilityMedia;
        Assert.IsNotNull(details);
        Assert.AreEqual(pe ? WindowsUtilityMediaKind.WindowsPe : WindowsUtilityMediaKind.ValidationOs, details.Kind);
        Assert.AreEqual("arm64", details.Architecture);
        Assert.AreEqual(new Version(10, 0, 26100, 9549), details.Version);
        CollectionAssert.AreEqual(new[] { "en-US" }, details.Languages.ToArray());
        Assert.IsNull(Probe(iso, 1).UtilityMedia);
    }

    [TestMethod, DataRow("OEM"), DataRow("sources"), DataRow("preset"), DataRow("setup"), DataRow("language"),
     DataRow("machine"), DataRow("bios"), DataRow("catalog"), DataRow("lba"), DataRow("esp"), DataRow("wim")]
    public void IncompleteSetupUnknownRescueAndBrokenBootMediaDoNotQualify(string scenario)
    {
        var files = PeFiles(scenario == "machine" ? 0x8664 : 0xaa64);
        switch (scenario)
        {
            case "OEM": files.Add("OEM/recover.bin", [1]); break;
            case "sources": files.Add("sources/unknown.wim", Image(false)); break;
            case "preset": files.Add("Autounattend.xml", [1]); break;
            case "setup": files["sources/boot.wim"] = Image(true, name: "Microsoft Windows Setup (arm64)"); break;
            case "language": files["sources/boot.wim"] = Image(true, language: ""); break;
            case "wim": files["sources/boot.wim"] = new byte[208]; break;
        }
        byte[] iso = Disc(files, scenario == "bios" ? (byte)0 : (byte)0xef);
        if (scenario == "catalog") iso[40 * Sector + 28]++;
        if (scenario == "lba") W32(iso, 40 * Sector + 40, 600);
        if (scenario == "esp") iso[41 * Sector + 510] = 0;
        var p = Probe(iso);
        Assert.IsFalse(p.IsSupported); Assert.IsNull(p.UtilityMedia);
    }

    [TestMethod, DataRow("flags"), DataRow("name"), DataRow("edition"), DataRow("preset"),
     DataRow("setup"), DataRow("bootable"), DataRow("missing")]
    public void ValidationPreviewRequiresTheNamedInstallImageOnDeploymentMedia(string scenario)
    {
        var files = new Dictionary<string, byte[]> { ["ValidationOS.wim"] = Image(false,
            name: scenario == "name" ? "winvos_boot" : null, edition: scenario == "edition" ? "Professional" : null,
            flags: scenario == "flags" ? "winvos_boot" : null) };
        if (scenario == "preset") files["sources/PID.txt"] = [1];
        if (scenario == "setup") files["setup.exe"] = [1];
        if (scenario == "missing") files.Clear();
        var p = Probe(Disc(files, scenario == "bootable" ? (byte)0xef : null));
        Assert.IsFalse(p.IsSupported); Assert.IsNull(p.UtilityMedia);
    }
}
