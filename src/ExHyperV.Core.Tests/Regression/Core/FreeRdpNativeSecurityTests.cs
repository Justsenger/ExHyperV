using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class FreeRdpNativeSecurityTests
{
    private static MemoryStream BuildMinimalPackage()
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var dll = archive.CreateEntry("ExHyperV.FreeRdp.dll");
            using (var writer = new StreamWriter(dll.Open(), Encoding.ASCII))
                writer.Write("MZ-fake-freerdp-payload");

            var manifest = archive.CreateEntry("sha256.json");
            using (var writer = new StreamWriter(manifest.Open(), Encoding.UTF8))
                writer.Write("{}");
        }
        stream.Position = 0;
        return stream;
    }

    private static void CreateJunction(string junctionPath, string targetPath)
    {
        var psi = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("/c");
        psi.ArgumentList.Add("mklink");
        psi.ArgumentList.Add("/J");
        psi.ArgumentList.Add(junctionPath);
        psi.ArgumentList.Add(targetPath);
        using var proc = Process.Start(psi)!;
        proc.WaitForExit();
        Assert.AreEqual(0, proc.ExitCode, "Failed to create test directory junction.");
    }

    private static void SafeCleanupDirectory(string root)
    {
        if (!Directory.Exists(root)) return;
        foreach (string sub in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
                     .OrderByDescending(p => p.Length))
        {
            if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0)
                Directory.Delete(sub, recursive: false);
        }
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            Directory.Delete(root, recursive: false);
        else
            Directory.Delete(root, recursive: true);
    }

    [TestMethod]
    public void ElevatedDefaultCacheRootResolvesToProgramFilesAndNeverUserWritableDirs()
    {
        string elevatedRoot = FreeRdpNative.ResolveDefaultCacheRoot(elevated: true);
        string programFiles = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        string localAppData = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        string tempRoot = Path.GetFullPath(Path.GetTempPath());

        Assert.AreEqual(programFiles, elevatedRoot, ignoreCase: true);
        Assert.IsFalse(elevatedRoot.StartsWith(localAppData, StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(elevatedRoot.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase));

        string standardRoot = FreeRdpNative.ResolveDefaultCacheRoot(elevated: false);
        Assert.AreEqual(localAppData, standardRoot, ignoreCase: true);
    }

    [TestMethod]
    public void ElevatedStagingRejectsUserWritableRootAndProtectsAdminCacheHierarchy()
    {
        string tempBase = Path.Combine(Path.GetTempPath(), "ExHyperV-F1-Acl-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempBase);
        try
        {
            // Explicitly ensure BUILTIN\Users has write access so elevated verification must reject it.
            var weakDir = new DirectoryInfo(tempBase);
            var weakAcl = weakDir.GetAccessControl();
            weakAcl.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                FileSystemRights.Write,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            weakDir.SetAccessControl(weakAcl);

            using var pkg = BuildMinimalPackage();
            Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                FreeRdpNative.StagePackageCore(pkg, tempBase, "win-arm64", "test-id", elevated: true));

            if (!FreeRdpNative.IsProcessElevated()) return;

            string protectedBase = Path.Combine(Path.GetTempPath(), "ExHyperV-F1-Admin-" + Guid.NewGuid().ToString("N"));
            FileSystemAclExtensions.CreateDirectory(FreeRdpNative.CreateAdminOnlyDirectorySecurity(), protectedBase);
            try
            {
                pkg.Position = 0;
                var staged = FreeRdpNative.StagePackageCore(pkg, protectedBase, "win-arm64", "test-id", elevated: true);
                try
                {
                    FreeRdpNative.VerifyAdminOnlyDirectory(staged.Folder, requireProtectedDacl: true);
                    Assert.IsTrue(File.Exists(Path.Combine(staged.Folder, "ExHyperV.FreeRdp.dll")));
                }
                finally
                {
                    foreach (var l in staged.Locks) l.Dispose();
                    staged.FolderPin.Dispose();
                }
            }
            finally
            {
                SafeCleanupDirectory(protectedBase);
            }
        }
        finally
        {
            SafeCleanupDirectory(tempBase);
        }
    }

    [TestMethod]
    public void StagingPurgesPlantedSideloadDllsAndBlocksLockedForeignFiles()
    {
        string root = Path.Combine(Path.GetTempPath(), "ExHyperV-F1-Sideload-" + Guid.NewGuid().ToString("N"));
        string folder = Path.Combine(root, "ExHyperV", "console-native", "win-x64", "id01");
        Directory.CreateDirectory(folder);
        try
        {
            string[] plantedDlls = ["credui.dll", "dbghelp.dll", "ncrypt.dll", "IPHLPAPI.DLL"];
            foreach (string dll in plantedDlls)
                File.WriteAllText(Path.Combine(folder, dll), "malicious-sideload");
            Directory.CreateDirectory(Path.Combine(folder, "planted-subdir"));
            File.WriteAllText(Path.Combine(folder, "planted-subdir", "payload.dll"), "nested");

            using var pkg = BuildMinimalPackage();
            var staged = FreeRdpNative.StagePackageCore(pkg, root, "win-x64", "id01", elevated: false);
            try
            {
                foreach (string dll in plantedDlls)
                    Assert.IsFalse(File.Exists(Path.Combine(folder, dll)), $"Planted {dll} was not purged.");
                Assert.IsFalse(Directory.Exists(Path.Combine(folder, "planted-subdir")));
                CollectionAssert.AreEquivalent(
                    new[] { "ExHyperV.FreeRdp.dll", "sha256.json" },
                    Directory.GetFileSystemEntries(folder).Select(Path.GetFileName).ToArray());
            }
            finally
            {
                foreach (var l in staged.Locks) l.Dispose();
                staged.FolderPin.Dispose();
            }

            // If an attacker holds a planted sideload DLL locked so it cannot be deleted, staging must abort.
            string lockedPlanted = Path.Combine(folder, "credui.dll");
            using (var attackerHold = new FileStream(lockedPlanted, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                pkg.Position = 0;
                Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                    FreeRdpNative.StagePackageCore(pkg, root, "win-x64", "id01", elevated: false));
            }
        }
        finally
        {
            SafeCleanupDirectory(root);
        }
    }

    [TestMethod]
    public void StagingRejectsNtfsJunctionOnAncestorOrCacheSubdirectory()
    {
        string root = Path.Combine(Path.GetTempPath(), "ExHyperV-F1-Junc-" + Guid.NewGuid().ToString("N"));
        string redirectTarget = Path.Combine(Path.GetTempPath(), "ExHyperV-F1-Target-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "ExHyperV"));
        Directory.CreateDirectory(redirectTarget);
        try
        {
            string junction = Path.Combine(root, "ExHyperV", "console-native");
            CreateJunction(junction, redirectTarget);

            using var pkg = BuildMinimalPackage();
            Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                FreeRdpNative.StagePackageCore(pkg, root, "win-arm64", "id02", elevated: false));
            Assert.AreEqual(0, Directory.GetFileSystemEntries(redirectTarget).Length);
        }
        finally
        {
            SafeCleanupDirectory(root);
            SafeCleanupDirectory(redirectTarget);
        }
    }
}
