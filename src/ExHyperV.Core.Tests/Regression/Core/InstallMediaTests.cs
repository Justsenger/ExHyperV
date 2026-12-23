using System.Runtime.InteropServices;
using System.Text;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class InstallMediaTests
{
    internal const int Sector = 2048;
    internal static void W16(byte[] b, int p, int value) => BitConverter.GetBytes((ushort)value).CopyTo(b, p);
    internal static void W32(byte[] b, int p, long value) => BitConverter.GetBytes((uint)value).CopyTo(b, p);
    internal static void W64(byte[] b, int p, ulong value) => BitConverter.GetBytes(value).CopyTo(b, p);

    internal static byte[] Wim(bool boot = false, string? overrideXml = null, int? imageCount = null)
    {
        static string Image(int index, string type, string edition, string lang) =>
            $"<IMAGE INDEX='{index}'><NAME>Image {index}</NAME><WINDOWS><ARCH>9</ARCH><EDITIONID>{edition}</EDITIONID>" +
            $"<INSTALLATIONTYPE>{type}</INSTALLATIONTYPE><VERSION><MAJOR>10</MAJOR><MINOR>0</MINOR><BUILD>22621</BUILD></VERSION>" +
            $"<LANGUAGES><LANGUAGE>{lang}</LANGUAGE></LANGUAGES></WINDOWS></IMAGE>";
        string pe = Image(1, "WindowsPE", "WindowsPE", "de-DE");
        string xml = overrideXml ?? ("<WIM>" + (boot ? pe : pe + Image(2, "Client", "CoreSingleLanguage", "en-US")
            + Image(3, "Server Core", "ServerStandard", "zh-CN")) + "</WIM>");
        var content = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(xml)).ToArray();
        byte[] result = new byte[209 + content.Length];
        "MSWIM\0\0\0"u8.CopyTo(result);
        W32(result, 8, 208); W32(result, 12, 0x10d00);
        W16(result, 40, 1); W16(result, 42, 1); W32(result, 44, imageCount ?? (boot ? 1 : 3));
        W64(result, 72, (uint)content.Length | (2UL << 56)); W64(result, 80, 209); W64(result, 88, (ulong)content.Length);
        if (boot)
        {
            W64(result, 96, (2UL << 56) | 1); W64(result, 104, 208); W64(result, 112, 1); W32(result, 120, 1);
        }
        content.CopyTo(result, 209);
        return result;
    }

    internal static byte[] Iso(bool joliet, string installName = "INSTALL.ESD", bool presets = false,
        byte[]? bootImage = null, byte[]? installImage = null, string? langIni = null,
        byte[]? secondPart = null, string? productIni = null, bool languagePack = false, bool preload = false)
    {
        byte[] iso = new byte[46 * Sector];
        byte[] Record(string name, int block, int length, int flags)
        {
            var n = name.Length == 0 ? new byte[1] : (joliet ? Encoding.BigEndianUnicode : Encoding.ASCII).GetBytes(name);
            byte[] r = new byte[(33 + n.Length + 1) & ~1];
            r[0] = (byte)r.Length;
            W32(r, 2, block); W32(r, 10, length);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(r.AsSpan(6), block);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(r.AsSpan(14), length);
            r[25] = (byte)flags; r[28] = r[31] = 1; r[32] = (byte)n.Length; n.CopyTo(r, 33);
            return r;
        }
        int vd = 16 * Sector;
        iso[vd] = (byte)(joliet ? 2 : 1);
        "CD001"u8.CopyTo(iso.AsSpan(vd + 1)); iso[vd + 6] = 1;
        if (joliet) "%/E"u8.CopyTo(iso.AsSpan(vd + 88));
        W16(iso, vd + 128, Sector);
        Record("", 20, Sector * 2, 2).CopyTo(iso, vd + 156);
        iso[vd + Sector] = 255; "CD001"u8.CopyTo(iso.AsSpan(vd + Sector + 1));
        if (presets) Record("AUTOUNATTEND.XML;1", 37, 0, 0).CopyTo(iso, 20 * Sector);
        int rootNext = 21 * Sector;
        void AddRootDirectory(string name, int sector)
        {
            var record = Record(name, sector, Sector, 2);
            record.CopyTo(iso, rootNext);
            rootNext += record.Length;
        }
        AddRootDirectory("SOURCES", 23);
        var boot = bootImage ?? Wim(true); var install = installImage ?? Wim();
        boot.CopyTo(iso, 24 * Sector);
        // The WIM header itself crosses nonadjacent extents.
        install.AsSpan(0, 100).CopyTo(iso.AsSpan(29 * Sector));
        install.AsSpan(100).CopyTo(iso.AsSpan(33 * Sector));
        int p = 23 * Sector;
        void Emit(byte[] entry) { entry.CopyTo(iso, p); p += entry.Length; }
        Emit(Record("BOOT.WIM;1", 24, boot.Length, 0));
        int sourceEnd = p;
        if (preload) { AddRootDirectory("PRELOAD", 45); p = 45 * Sector; }
        Emit(Record(installName + ";1", 29, 100, 128));
        Emit(Record(installName + ";1", 33, install.Length - 100, 0));
        if (secondPart != null)
        {
            secondPart.CopyTo(iso, 40 * Sector);
            Emit(Record(preload ? "BASE2.SWM;1" : "INSTALL2.SWM;1", 40, secondPart.Length, 0));
        }
        if (preload) p = sourceEnd;
        if (presets) { Emit(Record("EI.CFG;1", 37, 0, 0)); Emit(Record("PID.TXT;1", 37, 0, 0)); }
        if (langIni != null)
        {
            var ini = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(langIni)).ToArray();
            ini.CopyTo(iso, 38 * Sector);
            Emit(Record("LANG.INI;1", 38, ini.Length, 0));
        }
        if (productIni != null)
        {
            byte[] ini = Encoding.UTF8.GetBytes(productIni);
            ini.CopyTo(iso, 41 * Sector);
            Emit(Record("PRODUCT.INI;1", 41, ini.Length, 0));
        }
        if (languagePack)
        {
            AddRootDirectory("LANGPACKS", 42);
            Record("en-US", 43, Sector, 2).CopyTo(iso, 42 * Sector);
            Record("lp.cab;1", 44, 36, 0).CopyTo(iso, 43 * Sector);
            "MSCF"u8.CopyTo(iso.AsSpan(44 * Sector));
        }
        return iso;
    }

    private static byte[] IsoWithEiCfg(string content)
    {
        byte[] data = Encoding.UTF8.GetBytes(content);
        byte[] iso = Iso(false, "INSTALL.ESD", false);
        data.CopyTo(iso, 37 * Sector);
        var entries = new[] { ("BOOT.WIM;1", 24, Wim(true).Length), ("INSTALL.ESD;1", 29, 100), ("EI.CFG;1", 37, data.Length) };
        int p = 23 * Sector;
        foreach (var (name, block, len) in entries)
        {
            byte[] n = Encoding.ASCII.GetBytes(name);
            byte[] r = new byte[(33 + n.Length + 1) & ~1];
            if (name == "INSTALL.ESD;1")
            {
                byte[] r1 = new byte[(33 + n.Length + 1) & ~1];
                r1[0] = (byte)r1.Length; W32(r1, 2, 29); W32(r1, 10, 100); r1[25] = 128; r1[28] = r1[31] = 1; r1[32] = (byte)n.Length; n.CopyTo(r1, 33);
                r1.CopyTo(iso, p); p += r1.Length;
                int rem = Wim().Length - 100;
                r[0] = (byte)r.Length; W32(r, 2, 33); W32(r, 10, rem); r[28] = r[31] = 1; r[32] = (byte)n.Length; n.CopyTo(r, 33);
                r.CopyTo(iso, p); p += r.Length;
                continue;
            }
            r[0] = (byte)r.Length; W32(r, 2, block); W32(r, 10, len); r[28] = r[31] = 1; r[32] = (byte)n.Length; n.CopyTo(r, 33);
            r.CopyTo(iso, p); p += r.Length;
        }
        return iso;
    }

    internal static WindowsInstallMediaProbe Probe(byte[] iso, int gen = 2, Architecture arch = Architecture.X64)
        => WindowsInstallationMedia.Probe(new MemoryStream(iso), gen, arch, default);

    [TestMethod]
    public void Arm64CanPreviewTheQualifiedX64ChoicesWithoutEnablingInstallation()
    {
        byte[] iso = Iso(false);
        var native = Probe(iso);
        var arm = Probe(iso, 2, Architecture.Arm64);
        Assert.IsFalse(arm.IsSupported);
        Assert.AreEqual("NoCompatibleImage", arm.UnsupportedReason);
        Assert.AreEqual(0, native.X64PreviewEditions.Count);
        CollectionAssert.AreEqual(native.Editions.Where(e => e.IsCompatible && !e.RequiresKeyWarning && e.Languages.Count > 0)
            .Select(e => e.Index).ToArray(), arm.X64PreviewEditions.Select(e => e.Index).ToArray());
        Assert.IsTrue(arm.X64PreviewEditions.Count > 0);
        foreach (var edition in arm.X64PreviewEditions)
        {
            Assert.IsFalse(edition.IsCompatible);
            Assert.ThrowsExactly<ArgumentException>(() => UnattendAnswerBuilder.Build(Guid.NewGuid(), Guid.NewGuid(),
                edition, 2, "testvm", "TestUser", "test value", edition.Languages[0], true, false, false));
        }
        Assert.AreEqual(0, Probe(iso, 1, Architecture.Arm64).X64PreviewEditions.Count);
        Assert.AreEqual(0, Probe(Iso(false, presets: true), 2, Architecture.Arm64).X64PreviewEditions.Count);
        Assert.AreEqual(0, Probe(IsoWithEiCfg("[EditionID]\nUnknownSku"), 2, Architecture.Arm64).X64PreviewEditions.Count);
        CollectionAssert.AreEqual(new[] { "CoreSingleLanguage" },
            Probe(IsoWithEiCfg("[EditionID]\nCoreSingleLanguage"), 2, Architecture.Arm64).X64PreviewEditions.Select(e => e.EditionId).ToArray());
    }

    private const string ChineseSetup = "[Available UI Languages]\r\nzh-cn = 3\r\n[Fallback Languages]\r\nzh-cn = en-us";

    private static WindowsInstallMediaProbe ProbeSparseArmMedia(string? ini, string flags = "Professional",
        string windowsFields = "", int imageCount = 1, bool presets = false)
    {
        const string version = "<ARCH>12</ARCH><VERSION><MAJOR>10</MAJOR><MINOR>0</MINOR><BUILD>29683</BUILD><SPBUILD>1000</SPBUILD></VERSION>";
        var boot = Wim(true, $"<WIM><IMAGE INDEX='1'><WINDOWS>{version}<EDITIONID>WindowsPE</EDITIONID><LANGUAGES><LANGUAGE>zh-CN</LANGUAGE></LANGUAGES></WINDOWS></IMAGE></WIM>");
        var images = Enumerable.Range(1, imageCount).Select(index =>
            $"<IMAGE INDEX='{index}'><WINDOWS>{version}{windowsFields}</WINDOWS><NAME>Windows 11 专业版</NAME><FLAGS>{flags}</FLAGS></IMAGE>");
        var install = Wim(false, "<WIM>" + string.Concat(images) + "</WIM>", imageCount);
        return Probe(Iso(false, "INSTALL.WIM", presets, boot, install, ini), arch: Architecture.Arm64);
    }

    [TestMethod]
    public void SparseSingleImageArmMediaUsesSkuFlagAndConfirmedDistributionLanguage()
    {
        var result = ProbeSparseArmMedia(ChineseSetup);
        Assert.IsTrue(result.IsSupported, result.UnsupportedReason);
        var edition = result.Editions.Single();
        Assert.AreEqual("Professional", edition.EditionId);
        Assert.AreEqual("Client", edition.InstallationType);
        Assert.IsFalse(edition.RequiresKeyWarning);
        Assert.IsTrue(edition.UseImageIndexDeployment);
        CollectionAssert.AreEqual(new[] { "zh-CN" }, edition.Languages.ToArray());
        Assert.AreEqual("PresetConflict", ProbeSparseArmMedia(ChineseSetup, presets: true).UnsupportedReason);
    }

    [TestMethod]
    public void SparseMetadataDoesNotOverrideIndexDeclarationsOrGuessAcrossImages()
    {
        const string explicitFields = "<EDITIONID>Education</EDITIONID><INSTALLATIONTYPE>Client</INSTALLATIONTYPE><LANGUAGES><LANGUAGE>de-DE</LANGUAGE></LANGUAGES>";
        var explicitEdition = ProbeSparseArmMedia(ChineseSetup, windowsFields: explicitFields).Editions.Single();
        Assert.AreEqual("Education", explicitEdition.EditionId);
        CollectionAssert.AreEqual(new[] { "de-DE" }, explicitEdition.Languages.ToArray());
        var defaultOnly = ProbeSparseArmMedia(ChineseSetup, windowsFields: "<LANGUAGES><DEFAULT>fr-FR</DEFAULT></LANGUAGES>").Editions.Single();
        CollectionAssert.AreEqual(new[] { "fr-FR" }, defaultOnly.Languages.ToArray());
        Assert.AreEqual("NoUnattendedEdition", ProbeSparseArmMedia(ChineseSetup, "UnknownEdition").UnsupportedReason);
        Assert.AreEqual("NoUnattendedEdition", ProbeSparseArmMedia(ChineseSetup, "ServerStandard").UnsupportedReason);
        var multiple = ProbeSparseArmMedia(ChineseSetup, imageCount: 2);
        Assert.AreEqual("NoUnattendedEdition", multiple.UnsupportedReason);
        Assert.IsTrue(multiple.Editions.All(e => e.Languages.Count == 0));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("[Fallback Languages]\nzh-cn = 3")]
    [DataRow("[Available UI Languages]\nfr-FR = 3")]
    [DataRow("[Available UI Languages]\nzh-cn = 0")]
    [DataRow("[Available UI Languages]\nzh-cn = 3\nen-us = 0")]
    public void SparseMediaRequiresAnUnambiguousLanguage(string? ini)
    {
        Assert.AreEqual("NoUnattendedEdition", ProbeSparseArmMedia(ini).UnsupportedReason);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void MultiExtentAndSectorPaddingKeepLanguagesScopedToIndex(bool joliet)
    {
        var result = Probe(Iso(joliet));
        Assert.IsTrue(result.IsSupported, result.UnsupportedReason);
        CollectionAssert.AreEqual(new[] { 2, 3 }, result.Editions.Select(e => e.Index).ToArray());
        CollectionAssert.AreEqual(new[] { "en-US" }, result.Editions[0].Languages.ToArray());
        CollectionAssert.AreEqual(new[] { "zh-CN" }, result.Editions[1].Languages.ToArray());
        Assert.IsTrue(result.Editions[0].IsSingleLanguage);
        Assert.IsTrue(result.Editions[1].IsServerCore);
        Assert.IsFalse(result.Editions[1].RequiresKeyWarning);
        Assert.IsTrue(result.Editions[1].UseImageIndexDeployment);
        Assert.IsFalse(Probe(Iso(joliet), 1, Architecture.Arm64).IsSupported);
    }

    [TestMethod]
    public void PresetsSplitAndOutOfBoundsExtentsDowngrade()
    {
        var preset = Probe(Iso(true, "INSTALL.WIM", true));
        Assert.IsTrue(preset.HasEmbeddedAutounattend && preset.HasEiCfg && preset.HasPidTxt);
        Assert.AreEqual("PresetConflict", preset.UnsupportedReason);
        Assert.AreEqual("NoCompatibleImage", Probe(Iso(true, "INSTALL.WIM", true), 2, Architecture.Arm64).UnsupportedReason);

        var channelOnly = Probe(IsoWithEiCfg("[Channel]\r\nvolume\r\n\r\n[VL]\r\n1\r\n"));
        Assert.IsTrue(channelOnly.HasEiCfg);
        Assert.IsTrue(channelOnly.IsSupported, channelOnly.UnsupportedReason);

        var editionLocked = Probe(IsoWithEiCfg("[EditionID]\r\nProfessional\r\n[Channel]\r\nRetail\r\n"));
        Assert.IsTrue(editionLocked.HasEiCfg);
        Assert.AreEqual("PresetConflict", editionLocked.UnsupportedReason);
        var matching = Probe(IsoWithEiCfg("[EditionID]\r\ncoresinglelanguage\r\n[Channel]\r\nRetail\r\n"));
        Assert.IsTrue(matching.IsSupported, matching.UnsupportedReason);
        CollectionAssert.AreEqual(new[] { 2 }, matching.Editions.Select(e => e.Index).ToArray());

        Assert.AreEqual("SplitImage", Probe(Iso(false, "INSTALL.SWM")).UnsupportedReason);
        var corrupt = Iso(false);
        W32(corrupt, 23 * Sector + 2, uint.MaxValue);
        Assert.IsFalse(Probe(corrupt).IsSupported);
        W32(corrupt, 21 * Sector + 2, 20);
        Assert.IsFalse(Probe(corrupt).IsSupported);
    }

    [TestMethod]
    public void SplitImagesRequireACompleteSingleSetWithSequentialHeaders()
    {
        var first = Wim();
        var second = new byte[258];
        var id = Guid.NewGuid();
        W32(first, 16, 8);
        W16(first, 42, 2);
        W64(first, 48, (2UL << 56) | 50);
        W64(first, 56, (ulong)first.Length);
        W64(first, 64, 50);
        Array.Resize(ref first, first.Length + 50);
        id.TryWriteBytes(first.AsSpan(24, 16));
        first.AsSpan(0, 208).CopyTo(second);
        W16(second, 40, 2);
        W64(second, 56, 208);
        WindowsInstallMediaProbe Check(byte[]? next) => Probe(Iso(false, "INSTALL.SWM", installImage: first, secondPart: next));
        var complete = Check(second);
        Assert.IsTrue(complete.IsSupported, complete.UnsupportedReason);
        Assert.IsTrue(complete.Editions.All(i => i.UseImageIndexDeployment));
        Assert.IsFalse(complete.Editions.Any(i => i.UsesPreloadSplitImage));
        var recovery = Probe(Iso(false, "BASE.SWM", installImage: first, secondPart: second, preload: true));
        Assert.IsTrue(recovery.IsSupported, recovery.UnsupportedReason);
        Assert.IsTrue(recovery.Editions.All(i => i.UseImageIndexDeployment && i.UsesPreloadSplitImage));
        Assert.AreEqual("SplitImage", Check(null).UnsupportedReason);
        Assert.AreEqual("SplitImage", Check(second[..208]).UnsupportedReason);
        second[24] ^= 1;
        Assert.AreEqual("SplitImage", Check(second).UnsupportedReason);
        second[24] ^= 1;
        W16(second, 40, 1);
        Assert.AreEqual("SplitImage", Check(second).UnsupportedReason);
    }

    [TestMethod]
    public void IndexedServerUsesOnlyItsOwnDistributionDefaultAtOobe()
    {
        const string key = "AAAAA-BBBBB-CCCCC-DDDDD-EEEEE";
        const string other = "11111-22222-33333-44444-55555";
        WindowsInstallEdition Server(string data) => Probe(Iso(false, productIni: data)).Editions.Single(e => e.IsServerCore);
        var exact = Server("[cmi]\nSERVERSTANDARD=" + other + "\nserverstandardCore=" + key);
        Assert.IsTrue(exact.UseImageIndexDeployment);
        Assert.AreEqual(key, exact.MediaSetupKey);
        Assert.AreEqual(other, Server("[cmi]\nServerStandard=" + other).MediaSetupKey);
        Assert.IsNull(Server("[cmi]\nServerDataCenterCore=" + key).MediaSetupKey);
        Assert.IsNull(Server("[other]\nServerStandardCore=" + key).MediaSetupKey);
        Assert.IsNull(Server("[cmi]\nServerStandard=" + other + "\nServerStandardCore=0").MediaSetupKey);
    }

    [TestMethod]
    public void FoundationRequiresADeclaredSkuItsMediaKeyAndDistributionPack()
    {
        const string v = "<ARCH>12</ARCH><VERSION><MAJOR>10</MAJOR><MINOR>0</MINOR><BUILD>10586</BUILD></VERSION>";
        const string language = "[Available UI Languages]\nen-US=1\n[Fallback Languages]\nen-US=en-US";
        const string key = "AAAAA-BBBBB-CCCCC-DDDDD-EEEEE";
        const string cmi = "[cmi]\nServerARM64=" + key;
        var boot = Wim(true, $"<WIM><IMAGE INDEX='1'><WINDOWS>{v}<EDITIONID>WindowsPE</EDITIONID><LANGUAGES><LANGUAGE>en-US</LANGUAGE></LANGUAGES></WINDOWS></IMAGE></WIM>");
        string Image(int index, string editions) => $"<IMAGE INDEX='{index}'><FLAGS>Windows Foundation</FLAGS><DESCRIPTION>Windows Server EDITIONS:{editions}</DESCRIPTION><WINDOWS>{v}</WINDOWS></IMAGE>";
        var install = Wim(false, "<WIM>" + Image(1, "SERVERARM64,SERVERWEB") + Image(2, "") + "</WIM>", 2);
        WindowsInstallMediaProbe Check(string product, bool pack) => Probe(Iso(false, "INSTALL.WIM", bootImage: boot,
            installImage: install, langIni: language, productIni: product, languagePack: pack), arch: Architecture.Arm64);
        var complete = Check(cmi, true);
        Assert.IsTrue(complete.IsSupported, complete.UnsupportedReason);
        var first = complete.Editions[0];
        Assert.AreEqual("ServerARM64", first.EditionId);
        Assert.IsFalse(first.UseImageIndexDeployment);
        Assert.AreEqual(key, UnattendAnswerBuilder.SetupKey(first));
        CollectionAssert.AreEqual(new[] { "en-US" }, first.Languages.ToArray());
        Assert.IsTrue(complete.Editions[1].RequiresKeyWarning);
        Assert.AreEqual("NoUnattendedEdition", Check(cmi, false).UnsupportedReason);
        Assert.AreEqual("NoUnattendedEdition", Check("[other]\nServerARM64=" + key, true).UnsupportedReason);
        Assert.AreEqual("NoUnattendedEdition", Check(cmi + "\nServerARM64=" + key, true).UnsupportedReason);
        Assert.AreEqual("NoUnattendedEdition", Check("[cmi]\nServerARM64=0", true).UnsupportedReason);
    }

    [TestMethod]
    public void HeaderAndResourceBoundariesRejectMalformedWims()
    {
        foreach (Action<byte[]> corrupt in new Action<byte[]>[] {
            h => h[0] = 0, h => W32(h, 8, 207), h => W16(h, 40, 2), h => W16(h, 42, 2),
            h => h[79] |= 4, h => h[79] |= 16, h => W64(h, 80, ulong.MaxValue), h => W64(h, 80, 207),
            h => W64(h, 88, 0), h => W64(h, 72, 16777217), h => W32(h, 16, 8) })
        {
            var h = Wim(); corrupt(h);
            Assert.ThrowsExactly<InvalidDataException>(() => Read(h));
        }
        Assert.ThrowsExactly<System.Xml.XmlException>(() => Read(Wim(false, "<!DOCTYPE WIM [<!ENTITY a 'x'>]><WIM/>")));
        Assert.ThrowsExactly<InvalidDataException>(() => Read(Wim()[..207]));
        var invalidPe = Wim(true); W32(invalidPe, 120, 0);
        Assert.ThrowsExactly<InvalidDataException>(() => Read(invalidPe, true));
        static void Read(byte[] b, bool pe = false) => WimMetadata.Read(new(new MemoryStream(b), [new(0, b.Length)], b.Length), pe, default);
    }
}
