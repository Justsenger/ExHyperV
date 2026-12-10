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
}
