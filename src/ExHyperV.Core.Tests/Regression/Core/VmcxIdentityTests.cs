using ExHyperV.Tools;
using ExHyperV.Services;
using ExHyperV.Vmcx;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass, TestCategory("Regression")]
public sealed class VmcxIdentityTests
{
    [TestMethod]
    public void CommitRejectsByteIdenticalReplacementBeforeCreatingBackup()
    {
        string root = Directory.CreateTempSubdirectory("ExHyperV-VmcxIdentity-").FullName;
        try
        {
            string path = Path.Combine(root, "source.vmcx");
            string original = Path.Combine(root, "original.vmcx");
            byte[] bytes = [1, 3, 5, 7];
            File.WriteAllBytes(path, bytes);
            // Substitute only the native parser so the test needs no Hyper-V fixture.
            var document = VmcxDocument.ReadVerified(path, (snapshot, owner) =>
            {
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(snapshot));
                return [
                    new(owner, 0, null, "RootNode", "/", null, false),
                    new(owner, 1, 0, "configuration", "/configuration", null, false),
                    new(owner, 2, 1, "manifest", "/configuration/manifest", null, false),
                    new(owner, 3, 2, "size", "/configuration/manifest/size", VmcxValue.Integer(0), false)
                ];
            });
            var edit = document.BeginEdit();
            edit.AddValue(document.Find("/configuration").Single(), "identity_test", VmcxValue.String("changed"));
            Assert.HasCount(0, edit.Validate());

            File.Move(path, original);
            File.Copy(original, path);
            Assert.AreNotEqual(HostDiskResource.Image(original), HostDiskResource.Image(path));

            Assert.ThrowsExactly<IOException>(() => edit.Commit());
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(original));
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
            Assert.HasCount(2, Directory.GetFileSystemEntries(root));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public void CommitPreservesDuplicateSiblingValueKeysLikeNicFeatureIds()
    {
        string root = Directory.CreateTempSubdirectory("ExHyperV-VmcxDupValues-").FullName;
        try
        {
            string path = Path.Combine(root, "nic-features.vmcx");
            using (var store = VmcxStore.CreateNewForTesting(path))
            using (var writer = store.BeginWrite())
            {
                const string xml =
                    "<configuration>" +
                      "<manifest>" +
                        "<size type=\"integer\">1</size>" +
                        "<vdev001>" +
                          "<device type=\"string\">2fc216b0-d2e2-4967-9b6d-b8a5c9ca2778</device>" +
                          "<flags type=\"integer\">1</flags>" +
                          "<instance type=\"string\">11111111-2222-3333-4444-555555555555</instance>" +
                          "<name type=\"string\">Synthetic Ethernet Port</name>" +
                        "</vdev001>" +
                      "</manifest>" +
                      "<_11111111-2222-3333-4444-555555555555_>" +
                        "<Connection>" +
                          "<Features>" +
                            "<Id type=\"string\">C885BFD1-ABB7-418F-8163-9F379C9F7166</Id>" +
                            "<Id type=\"string\">952C5004-4465-451C-8CB8-FA9AB382B773</Id>" +
                            "<Id type=\"string\">24AD3CE1-69BD-4978-B2AC-DAAD389D699C</Id>" +
                          "</Features>" +
                        "</Connection>" +
                      "</_11111111-2222-3333-4444-555555555555_>" +
                    "</configuration>";
                store.ImportXml(System.Text.Encoding.Unicode.GetBytes(xml), "");
                writer.Commit();
            }

            var doc = VmcxDocument.Read(path);
            var initialIds = doc.Find("/configuration/_11111111-2222-3333-4444-555555555555_/Connection/Features/Id");
            Assert.HasCount(3, initialIds);

            var edit = doc.BeginEdit();
            edit.AddValue(edit.Find("/configuration").Single(), "probe_commit", VmcxValue.String("ok"));
            var result = edit.Commit();
            Assert.IsTrue(result.Changed);

            var reloaded = VmcxDocument.Read(path);
            var afterIds = reloaded.Find("/configuration/_11111111-2222-3333-4444-555555555555_/Connection/Features/Id");
            Assert.HasCount(3, afterIds);
            CollectionAssert.AreEquivalent(
                new[]
                {
                    "C885BFD1-ABB7-418F-8163-9F379C9F7166",
                    "952C5004-4465-451C-8CB8-FA9AB382B773",
                    "24AD3CE1-69BD-4978-B2AC-DAAD389D699C"
                },
                afterIds.Select(e => e.Value!.GetString()).ToArray());
            Assert.AreEqual("ok", reloaded.Find("/configuration/probe_commit").Single().Value!.GetString());
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
