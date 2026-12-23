using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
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

    private static void WriteBundledDirectory(string directory, params (string Name, string Content)[] dlls)
    {
        Directory.CreateDirectory(directory);
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, content) in dlls)
        {
            byte[] payload = Encoding.ASCII.GetBytes(content);
            File.WriteAllBytes(Path.Combine(directory, name), payload);
            hashes[name] = Convert.ToHexString(SHA256.HashData(payload));
        }
        File.WriteAllText(Path.Combine(directory, "LICENSE-FreeRDP.txt"), "Apache-2.0", Encoding.UTF8);
        File.WriteAllText(Path.Combine(directory, "sha256.json"), JsonSerializer.Serialize(hashes), Encoding.UTF8);
    }

    [TestMethod]
    public void BundledDirectoryVerificationAcceptsValidManifestAndRejectsTamperingOrSideload()
    {
        string root = Path.Combine(Path.GetTempPath(), "ExHyperV-Bundled-Verify-" + Guid.NewGuid().ToString("N"));
        string dir = Path.Combine(root, "native", "freerdp");
        try
        {
            WriteBundledDirectory(dir,
                ("ExHyperV.FreeRdp.dll", "MZ-bridge-payload"),
                ("libfreerdp3.dll", "MZ-freerdp-payload"));

            var verified = FreeRdpNative.VerifyBundledDirectoryCore(dir, elevated: false);
            try
            {
                Assert.AreEqual(2, verified.Locks.Count);
                Assert.IsTrue(verified.FinalPaths.ContainsKey("ExHyperV.FreeRdp.dll"));
                Assert.IsTrue(verified.FinalPaths.ContainsKey("libfreerdp3.dll"));
            }
            finally
            {
                foreach (var l in verified.Locks) l.Dispose();
                verified.FolderPin.Dispose();
            }

            // Planted sideload DLL must be rejected outright.
            string sideload = Path.Combine(dir, "credui.dll");
            File.WriteAllText(sideload, "malicious-sideload");
            Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                FreeRdpNative.VerifyBundledDirectoryCore(dir, elevated: false));
            File.Delete(sideload);

            // Tampering with any listed DLL must fail SHA-256 verification.
            File.WriteAllText(Path.Combine(dir, "libfreerdp3.dll"), "MZ-tampered-payload");
            Assert.ThrowsExactly<InvalidDataException>(() =>
                FreeRdpNative.VerifyBundledDirectoryCore(dir, elevated: false));
        }
        finally
        {
            SafeCleanupDirectory(root);
        }
    }

    [TestMethod]
    public void BundledDirectoryElevatedChecksAclAndRejectsJunction()
    {
        string root = Path.Combine(Path.GetTempPath(), "ExHyperV-Bundled-Acl-" + Guid.NewGuid().ToString("N"));
        string weakDir = Path.Combine(root, "weak", "native", "freerdp");
        string realDir = Path.Combine(root, "real");
        string junctionRoot = Path.Combine(root, "via-junction");
        try
        {
            WriteBundledDirectory(weakDir, ("ExHyperV.FreeRdp.dll", "MZ-bridge"));
            var weakInfo = new DirectoryInfo(weakDir);
            var weakAcl = weakInfo.GetAccessControl();
            weakAcl.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                FileSystemRights.Write,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            weakInfo.SetAccessControl(weakAcl);

            Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                FreeRdpNative.VerifyBundledDirectoryCore(weakDir, elevated: true));

            WriteBundledDirectory(Path.Combine(realDir, "freerdp"), ("ExHyperV.FreeRdp.dll", "MZ-bridge"));
            Directory.CreateDirectory(junctionRoot);
            CreateJunction(Path.Combine(junctionRoot, "native"), realDir);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                FreeRdpNative.VerifyBundledDirectoryCore(Path.Combine(junctionRoot, "native", "freerdp"), elevated: false));

            if (!FreeRdpNative.IsProcessElevated()) return;

            string adminBase = Path.Combine(Path.GetTempPath(), "ExHyperV-Bundled-Admin-" + Guid.NewGuid().ToString("N"));
            var adminAcl = FreeRdpNative.CreateAdminOnlyDirectorySecurity();
            FileSystemAclExtensions.CreateDirectory(adminAcl, adminBase);
            try
            {
                string adminNativeParent = Path.Combine(adminBase, "native");
                string adminNative = Path.Combine(adminNativeParent, "freerdp");
                FileSystemAclExtensions.CreateDirectory(adminAcl, adminNativeParent);
                FileSystemAclExtensions.CreateDirectory(adminAcl, adminNative);
                WriteBundledDirectory(adminNative, ("ExHyperV.FreeRdp.dll", "MZ-bridge"));
                var verified = FreeRdpNative.VerifyBundledDirectoryCore(adminNative, elevated: true);
                try
                {
                    Assert.AreEqual(1, verified.Locks.Count);
                }
                finally
                {
                    foreach (var l in verified.Locks) l.Dispose();
                    verified.FolderPin.Dispose();
                }
            }
            finally
            {
                SafeCleanupDirectory(adminBase);
            }
        }
        finally
        {
            SafeCleanupDirectory(root);
        }
    }
}
