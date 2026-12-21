using System.Text;
using System.Xml.Linq;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class ImageIndexDeploymentTests
{
    private static readonly XNamespace Ns = "urn:schemas-microsoft-com:unattend";

    private static XDocument Answer(Guid vm, Guid token, int generation, string? mediaKey = null, bool preload = false) => UnattendAnswerBuilder.Build(vm, token,
        new(4, "Windows Server Desktop Experience", "ServerStandard", "Server", generation == 2 ? "arm64" : "amd64",
            new(10, 0, 26501, 1000), ["en-US"], true, useImageIndexDeployment: true,
            mediaSetupKey: mediaKey, usesPreloadSplitImage: preload),
        generation, "Guest", "NamedAdmin", "test only: 9A!", "en-US", true, false, false);

    [TestMethod]
    [DataRow(1, "convert mbr", "BIOS")]
    [DataRow(2, "convert gpt", "UEFI")]
    public void DeploymentUsesTheSelectedIndexAndOnlyPartitionsANewDisk(int generation, string scheme, string firmware)
    {
        var token = Guid.NewGuid();
        var answer = Answer(Guid.NewGuid(), token, generation);
        var (installed, files) = ImageIndexDeployment.Prepare(answer, token, generation);
        var boot = XDocument.Load(new MemoryStream(files["Autounattend.xml"]));
        var command = boot.Descendants(Ns + "Path").Single().Value;
        string scriptName = UnattendAnswerBuilder.ImageIndexScriptName(token);
        StringAssert.Contains(command, scriptName);
        StringAssert.EndsWith(command, " 4 sources");
        Assert.AreEqual("windowsPE", (string?)boot.Root!.Elements().Single().Attribute("pass"));
        Assert.IsFalse(boot.Descendants(Ns + "ProductKey").Any());
        Assert.IsFalse(boot.Descendants(Ns + "DiskConfiguration").Any());
        Assert.IsFalse(boot.ToString().Contains("NamedAdmin"));
        Assert.IsFalse(boot.ToString().Contains("test only"));
        CollectionAssert.AreEqual(new[] { "specialize", "oobeSystem" },
            installed.Root!.Elements().Select(e => (string)e.Attribute("pass")!).ToArray());
        Assert.AreEqual("NamedAdmin", installed.Descendants(Ns + "LocalAccount").Single().Element(Ns + "Name")!.Value);
        string builtin = installed.Descendants(Ns + "AdministratorPassword").Single().Element(Ns + "Value")!.Value;
        Assert.IsTrue(builtin.Length >= 16);
        Assert.AreNotEqual("test only: 9A!", builtin);
        StringAssert.Contains(installed.Descendants(Ns + "CommandLine").Single().Value, token.ToString("D"));
        var partitions = Encoding.ASCII.GetString(files["partition.txt"]).Split("\r\n");
        Assert.AreEqual("select disk 0", partitions[0]);
        CollectionAssert.Contains(partitions, scheme);
        Assert.IsFalse(partitions.Any(c => c.StartsWith("clean") || c.StartsWith("select partition") || c.Contains("noerr")));
        var script = Encoding.ASCII.GetString(files[scriptName]);
        StringAssert.Contains(script, "/Index:%1");
        StringAssert.Contains(script, @"/SWMFile:%%D:\%image%*.swm");
        StringAssert.Contains(script, $"/f {firmware}");
    }

    [TestMethod]
    public void IndexedServerUsesTheEditionMatchedMediaKeyForOobe()
    {
        const string key = "AAAAA-BBBBB-CCCCC-DDDDD-EEEEE";
        var token = Guid.NewGuid();
        var (installed, bootFiles) = ImageIndexDeployment.Prepare(Answer(Guid.NewGuid(), token, 2, key), token, 2);
        var specialize = installed.Root!.Elements().Single(s => (string?)s.Attribute("pass") == "specialize");
        var shell = specialize.Elements().Single(c => (string?)c.Attribute("name") == "Microsoft-Windows-Shell-Setup");
        Assert.AreEqual(key, shell.Element(Ns + "ProductKey")?.Value);
        var boot = XDocument.Load(new MemoryStream(bootFiles["Autounattend.xml"]));
        Assert.IsFalse(boot.Descendants(Ns + "ProductKey").Any());
    }

    [TestMethod]
    public void OemSplitDeploymentSelectsOnlyThePreloadBaseSet()
    {
        var token = Guid.NewGuid();
        var (_, files) = ImageIndexDeployment.Prepare(Answer(Guid.NewGuid(), token, 2, preload: true), token, 2);
        var boot = XDocument.Load(new MemoryStream(files["Autounattend.xml"]));
        StringAssert.EndsWith(boot.Descendants(Ns + "Path").Single().Value, " 4 preload");
        string script = Encoding.ASCII.GetString(files[UnattendAnswerBuilder.ImageIndexScriptName(token)]);
        StringAssert.Contains(script, "set \"image=preload\\base\"\r\n    set \"extensions=swm\"");
        StringAssert.Contains(script, "if not \"%count%\"==\"1\" exit /b 31");
    }

    [TestMethod]
    public void PublishedImageContainsTheBootAndInstalledAnswersAndErasesTheSecretSource()
    {
        string dir = Directory.CreateTempSubdirectory("ExHyperV-Indexed-").FullName;
        try
        {
            Guid vm = Guid.NewGuid(), token = Guid.NewGuid();
            var journal = new InstallJournal
            {
                Disk = new(vm, 2, "blank.vhdx", "blank-id", 0, "digest"),
                System = new("setup.iso", "file", "drive", "media", "empty"),
                RunToken = token, StoreDirectory = dir
            };
            var answer = Answer(vm, token, 2);
            journal.BuildIso(answer, deployByIndex: true);
            Assert.IsFalse(File.Exists(journal.XmlPath));
            Assert.AreEqual(0, Directory.GetFiles(Path.GetDirectoryName(journal.XmlPath)!).Length);
            string state = File.ReadAllText(Path.Combine(dir, vm.ToString("N"), "session.json"));
            Assert.IsFalse(state.Contains("NamedAdmin") || state.Contains("test only"));
            using var input = File.OpenRead(journal.IsoPath);
            var boot = UdfDirectory.TryRead(input, default)!["autounattend.xml"];
            var doc = XDocument.Load(new MemoryStream(boot.Read(0, (int)boot.Length)));
            Assert.AreEqual("windowsPE", (string?)doc.Root!.Elements().Single().Attribute("pass"));
            StringAssert.Contains(doc.Descendants(Ns + "Path").Single().Value, UnattendAnswerBuilder.ImageIndexScriptName(token));
            var bytes = File.ReadAllBytes(journal.IsoPath);
            Assert.IsTrue(bytes.AsSpan().IndexOf("test only: 9A!"u8) >= 0);
            Assert.IsTrue(bytes.AsSpan().IndexOf("wpeutil.exe reboot"u8) >= 0);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
