using System.Management;
using System.Security.AccessControl;
using System.Security.Principal;
using ExHyperV.Services;
using ExHyperV.Tools;

namespace ExHyperV.Core.Tests.Regression.Core;

[TestClass]
[TestCategory("Regression")]
public sealed class CoreHardeningRegressionTests
{
    [TestMethod]
    public void HostResourceLockElevatedSddlRequiresHighIntegrityAndExcludesPlainUserSid()
    {
        const string fakeUserSid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
        string elevated = HostResourceLock.BuildMutexSddl(fakeUserSid, elevated: true);
        Assert.Contains("S:(ML;;NW;;;HI)", elevated);
        Assert.Contains(";;;SY)", elevated);
        Assert.Contains(";;;BA)", elevated);
        Assert.DoesNotContain(fakeUserSid, elevated);

        string standard = HostResourceLock.BuildMutexSddl(fakeUserSid, elevated: false);
        Assert.Contains(fakeUserSid, standard);
    }

    [TestMethod]
    public void ProtectedStagingDirectoryResolvesProgramDataWhenElevated()
    {
        string elevatedRoot = ProtectedStagingDirectory.ResolveBaseRoot(elevated: true);
        string programData = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
        Assert.AreEqual(programData, elevatedRoot, ignoreCase: true);

        string tempRoot = Path.GetFullPath(Path.GetTempPath());
        Assert.IsFalse(elevatedRoot.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase),
            "Elevated staging root must never resolve inside user %TEMP%.");
    }

    [TestMethod]
    public void ProtectedStagingDirectoryCreatesRestrictedDirectoryAndRejectsReparsePoints()
    {
        string sandbox = Path.Combine(Path.GetTempPath(), "ExHyperV.CoreStagingTest." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sandbox);
        try
        {
            bool elevated = ProtectedStagingDirectory.IsCurrentProcessElevated();
            string created = ProtectedStagingDirectory.CreateCore("unit-test", elevated, sandbox);
            Assert.IsTrue(Directory.Exists(created));
            Assert.IsTrue(created.StartsWith(sandbox, StringComparison.OrdinalIgnoreCase));

            if (elevated)
            {
                var acl = new DirectoryInfo(created).GetAccessControl(AccessControlSections.Access);
                Assert.IsTrue(acl.AreAccessRulesProtected);
                foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                {
                    if (rule.AccessControlType != AccessControlType.Allow) continue;
                    var sid = (SecurityIdentifier)rule.IdentityReference;
                    Assert.IsTrue(
                        sid.IsWellKnown(WellKnownSidType.LocalSystemSid) || sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid),
                        $"Unexpected non-admin principal in elevated staging ACL: {sid.Value}");
                }
            }

            // Reparse point ancestor must be rejected.
            string targetDir = Path.Combine(sandbox, "real-target");
            string linkDir = Path.Combine(sandbox, "link-root");
            Directory.CreateDirectory(targetDir);
            Directory.CreateSymbolicLink(linkDir, targetDir);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                ProtectedStagingDirectory.CreateCore("reparse-test", elevated: false, customRoot: linkDir));
        }
        finally
        {
            try { Directory.Delete(sandbox, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void WbemNativeTryReleaseInApartmentHandlesNullHandleWithoutThrowing()
    {
        Assert.IsTrue(WbemNative.TryReleaseInApartment(0));
    }
}
