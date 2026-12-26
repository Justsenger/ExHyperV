using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using ExHyperV.Vmcx;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed partial class VmImportSecurityTests
{
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ZipChangesAfterPreviewAreRejectedBeforeImport(bool replaceWithIdenticalCopy)
    {
        string workspace = Directory.CreateTempSubdirectory("ExHyperV-ImportBinding-").FullName;
        try
        {
            string zip = Path.Combine(workspace, "source.zip");
            CreateImportZip(zip, "previewed");
            var prepared = await PrepareZipPreviewAsync(zip, workspace);
            await using var batch = prepared.Batch!;
            Assert.IsTrue(prepared.Result.Success, prepared.Result.Error);
            var session = batch.VirtualMachines.Single();
            string identity = HostDiskResource.Image(zip);

            if (replaceWithIdenticalCopy)
            {
                string original = Path.Combine(workspace, "original.zip");
                File.Move(zip, original);
                File.Copy(original, zip);
                Assert.AreNotEqual(identity, HostDiskResource.Image(zip));
                CollectionAssert.AreEqual(File.ReadAllBytes(original), File.ReadAllBytes(zip));
            }
            else
            {
                string modified = Path.Combine(workspace, "modified.zip");
                CreateImportZip(modified, "changed");
                File.WriteAllBytes(zip, File.ReadAllBytes(modified));
                Assert.AreEqual(identity, HostDiskResource.Image(zip));
            }

            string target = Path.Combine(workspace, "target");
            var result = await VmImportService.ImportAsync(session, new(VmImportGuidMode.GenerateNew)
            {
                ConfigurationDirectory = target,
                DiskDirectory = target
            });

            Assert.IsFalse(result.Success);
            Assert.AreEqual(ApiErrorKind.Conflict, result.Failure?.Kind);
            Assert.IsFalse(session.ImportStarted);
            Assert.IsFalse(Directory.Exists(target));
            Assert.HasCount(0, Directory.GetFileSystemEntries(workspace, "*.importing-*"));
        }
        finally { Directory.Delete(workspace, recursive: true); }
    }

    [TestMethod]
    public async Task ZipStagingRejectsJunctionAncestorsAndRollbackPreservesUnknownFiles()
    {
        string workspace = Directory.CreateTempSubdirectory("ExHyperV-ImportRollback-").FullName;
        string junction = Path.Combine(workspace, "junction");
        string target = Path.Combine(workspace, "imported");
        string diskTarget = Path.Combine(target, "Disks");
        bool diskTargetIsJunction = false;
        try
        {
            string external = Directory.CreateDirectory(Path.Combine(workspace, "external")).FullName;
            string externalSentinel = Path.Combine(external, "disk.vhdx");
            File.WriteAllText(externalSentinel, "outside staging");
            CreateJunction(junction, external);
            string zip = Path.Combine(workspace, "source.zip");
            CreateImportZip(zip, "previewed");
            var prepared = await PrepareZipPreviewAsync(zip, workspace);
            await using var batch = prepared.Batch!;
            Assert.IsTrue(prepared.Result.Success, prepared.Result.Error);
            var session = batch.VirtualMachines.Single();

            session.TargetConfigurationRoot = Path.Combine(junction, "imported");
            session.TargetDiskRoot = session.TargetConfigurationRoot;
            using (var source = File.OpenRead(zip))
                await Assert.ThrowsExactlyAsync<IOException>(() =>
                    VmImportService.ExtractArchiveToTargetStagingAsync(session, source, null, CancellationToken.None));
            CollectionAssert.AreEqual(new[] { externalSentinel }, Directory.GetFileSystemEntries(external));
            Assert.AreEqual("outside staging", File.ReadAllText(externalSentinel));

            session.TargetConfigurationRoot = target;
            session.TargetDiskRoot = diskTarget;
            using (var source = File.OpenRead(zip))
                await VmImportService.ExtractArchiveToTargetStagingAsync(session, source, null, CancellationToken.None);
            VmImportService.CommitZipStaging(session);

            string trackedConfig = session.MainConfigurationPath;
            string original = Path.Combine(workspace, "original.vmcx");
            File.Move(trackedConfig, original);
            File.WriteAllText(trackedConfig, "replacement at tracked path");
            string unknown = Path.Combine(target, "unknown.txt");
            File.WriteAllText(unknown, "untracked");
            string originalDisks = Path.Combine(workspace, "original-disks");
            Directory.Move(diskTarget, originalDisks);
            CreateJunction(diskTarget, external);
            diskTargetIsJunction = true;

            await session.DisposeAsync();
            Assert.AreEqual(VmImportCleanupState.Failed, session.CleanupState);
            Assert.IsFalse(File.Exists(Path.Combine(target, "metadata.txt")));
            Assert.IsTrue(File.GetAttributes(diskTarget).HasFlag(FileAttributes.ReparsePoint));
            Assert.AreEqual("previewed", File.ReadAllText(Path.Combine(originalDisks, "disk.vhdx")));
            Assert.AreEqual("replacement at tracked path", File.ReadAllText(trackedConfig));
            Assert.AreEqual("previewed", File.ReadAllText(original));
            Assert.AreEqual("untracked", File.ReadAllText(unknown));
            Assert.AreEqual("outside staging", File.ReadAllText(externalSentinel));
        }
        finally
        {
            if (Directory.Exists(junction)) Directory.Delete(junction, recursive: false);
            if (diskTargetIsJunction) Directory.Delete(diskTarget, recursive: false);
            Directory.Delete(workspace, recursive: true);
        }
    }

    private static Task<VmImportPreparationResult> PrepareZipPreviewAsync(string zip, string workspace)
        => VmImportService.PreparePreviewsCoreAsync(zip, new() { TemporaryDirectory = workspace },
            VmImportPlacementMode.HostDirectories,
            // The archive and staging are real. The fixture substitutes the native VMCX parser.
            path => [new VmcxNode { Path = "/configuration/properties/name", IsValue = true,
                Type = "String", Value = File.ReadAllText(path) }], null, CancellationToken.None);

    private static void CreateImportZip(string path, string contents)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var configuration = new StreamWriter(archive.CreateEntry($"Virtual Machines/{Guid.NewGuid():D}.vmcx").Open()))
            configuration.Write(contents);
        using (var disk = new StreamWriter(archive.CreateEntry("Virtual Hard Disks/disk.vhdx").Open()))
            disk.Write(contents);
        using var metadata = new StreamWriter(archive.CreateEntry("metadata.txt").Open());
        metadata.Write(contents);
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateHardLinkW(string lpFileName, string lpExistingFileName, nint lpSecurityAttributes);

    internal static byte[] BuildSyntheticVhdx(string? parentRelativePath = null)
    {
        // Minimal 320 KiB layout matching ReadVhdxMetadataAsync:
        // [0..8): "vhdxfile"
        // [192 KiB .. 256 KiB): "regi" region table pointing to metadata region at 256 KiB (64 KiB)
        // [256 KiB .. 320 KiB): "metadata" table with FileParameters, VirtualDiskSize, and optional ParentLocator
        byte[] image = new byte[320 * 1024];
        Encoding.ASCII.GetBytes("vhdxfile").CopyTo(image, 0);

        const int regiOffset = 192 * 1024;
        const int metaOffset = 256 * 1024;
        const int metaLength = 64 * 1024;
        Encoding.ASCII.GetBytes("regi").CopyTo(image, regiOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(regiOffset + 8, 4), 1u);

        var metadataRegionGuid = new Guid("8B7CA206-4790-4B9A-B8FE-575F050F886E");
        metadataRegionGuid.TryWriteBytes(image.AsSpan(regiOffset + 16, 16));
        BinaryPrimitives.WriteInt64LittleEndian(image.AsSpan(regiOffset + 32, 8), metaOffset);
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(regiOffset + 40, 4), metaLength);

        Encoding.ASCII.GetBytes("metadata").CopyTo(image, metaOffset);
        ushort entryCount = string.IsNullOrEmpty(parentRelativePath) ? (ushort)2 : (ushort)3;
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(metaOffset + 10, 2), entryCount);

        var fileParametersGuid = new Guid("CAA16737-FA36-4D43-B3B6-33F0AA44E76B");
        var sizeGuid = new Guid("2FA54224-CD1B-4876-B211-5DBED83BF4B8");
        var parentLocatorGuid = new Guid("A8D35F2D-B30B-454D-ABF7-D3D84834AB0C");

        // Item 0: FileParameters at +256 (8 bytes)
        int entry0 = metaOffset + 32;
        fileParametersGuid.TryWriteBytes(image.AsSpan(entry0, 16));
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(entry0 + 16, 4), 256);
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(entry0 + 20, 4), 8);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(metaOffset + 256 + 4, 4), string.IsNullOrEmpty(parentRelativePath) ? 0u : 2u);

        // Item 1: VirtualDiskSize at +264 (8 bytes)
        int entry1 = metaOffset + 64;
        sizeGuid.TryWriteBytes(image.AsSpan(entry1, 16));
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(entry1 + 16, 4), 264);
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(entry1 + 20, 4), 8);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(metaOffset + 264, 8), 1024UL * 1024 * 64);

        if (!string.IsNullOrEmpty(parentRelativePath))
        {
            byte[] keyBytes = Encoding.Unicode.GetBytes("relative_path");
            byte[] valBytes = Encoding.Unicode.GetBytes(parentRelativePath);
            int locatorLen = 20 + 12 + keyBytes.Length + valBytes.Length;
            int locatorOffset = 512;

            int entry2 = metaOffset + 96;
            parentLocatorGuid.TryWriteBytes(image.AsSpan(entry2, 16));
            BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(entry2 + 16, 4), locatorOffset);
            BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(entry2 + 20, 4), locatorLen);

            int absLoc = metaOffset + locatorOffset;
            BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(absLoc + 18, 2), 1);
            int keyOff = 20 + 12;
            int valOff = keyOff + keyBytes.Length;
            BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(absLoc + 20, 4), keyOff);
            BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(absLoc + 24, 4), valOff);
            BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(absLoc + 28, 2), (ushort)keyBytes.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(absLoc + 30, 2), (ushort)valBytes.Length);
            keyBytes.CopyTo(image, absLoc + keyOff);
            valBytes.CopyTo(image, absLoc + valOff);
        }

        return image;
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
        Assert.AreEqual(0, proc.ExitCode, "Failed to create directory junction.");
    }

    private static void SafeDeleteTree(string root)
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

    private static VmImportSession CreateTestSession(
        VmImportSourceKind kind,
        VmImportPlacementMode placement,
        string sourceRoot,
        string targetDiskRoot = "",
        Dictionary<string, string>? extractedPaths = null,
        Dictionary<string, long>? archiveEntries = null)
    {
        var session = (VmImportSession)Activator.CreateInstance(typeof(VmImportSession), nonPublic: true)!;
        void SetProp(string name, object? value) =>
            typeof(VmImportSession).GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
                .SetValue(session, value);

        SetProp("SourceKind", kind);
        SetProp("PlacementMode", placement);
        SetProp("SourceRoot", sourceRoot);
        SetProp("TargetDiskRoot", targetDiskRoot);
        if (extractedPaths != null)
        {
            SetProp("ExtractedArchivePaths", extractedPaths);
            SetProp("ArchiveFullyExtracted", true);
        }
        if (archiveEntries != null)
            SetProp("ArchiveEntries", archiveEntries);
        return session;
    }

    private static Task InvokeAddDiskChainAsync(
        VmImportSession session,
        string childPath,
        HashSet<string> paths,
        Dictionary<string, string> parents)
    {
        var method = typeof(VmImportService).GetMethod("AddDiskChainAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        return (Task)method.Invoke(null, [session, childPath, paths, parents, CancellationToken.None])!;
    }

    private static string InvokeResolveSourceDiskPath(VmImportSession session, string configuredPath)
    {
        var method = typeof(VmImportService).GetMethod("ResolveSourceDiskPath", BindingFlags.Static | BindingFlags.NonPublic)!;
        return (string)method.Invoke(null, [session, configuredPath])!;
    }

    [TestMethod]
    public async Task ZipAndHostDirectoriesEnforceStrictSourceBoundsAndRejectHardlinksAndNonDisks()
    {
        string workspace = Path.Combine(Path.GetTempPath(), "ExHyperV-F5-" + Guid.NewGuid().ToString("N"));
        string outsideDir = Path.Combine(workspace, "outside");
        string zipDiskDir = Path.Combine(workspace, "zip-disks");
        string folderSource = Path.Combine(workspace, "folder-source");
        Directory.CreateDirectory(outsideDir);
        Directory.CreateDirectory(zipDiskDir);
        Directory.CreateDirectory(Path.Combine(folderSource, "Virtual Hard Disks"));

        try
        {
            string outsideSecretTxt = Path.Combine(outsideDir, "secret.txt");
            File.WriteAllText(outsideSecretTxt, "top-secret-host-data");

            string outsideBaseVhdx = Path.Combine(outsideDir, "outside-base.vhdx");
            File.WriteAllBytes(outsideBaseVhdx, BuildSyntheticVhdx());

            // 1. ZIP session: extracted child disk whose ParentLocator points to ..\outside\secret.txt or ..\outside\outside-base.vhdx
            string zipChildTxtParent = Path.Combine(zipDiskDir, "child-txt.avhdx");
            File.WriteAllBytes(zipChildTxtParent, BuildSyntheticVhdx(@"..\outside\secret.txt"));

            string zipChildVhdxParent = Path.Combine(zipDiskDir, "child-outside.avhdx");
            File.WriteAllBytes(zipChildVhdxParent, BuildSyntheticVhdx(@"..\outside\outside-base.vhdx"));

            string zipBaseInside = Path.Combine(zipDiskDir, "inside-base.vhdx");
            File.WriteAllBytes(zipBaseInside, BuildSyntheticVhdx());
            string zipChildValid = Path.Combine(zipDiskDir, "child-valid.avhdx");
            File.WriteAllBytes(zipChildValid, BuildSyntheticVhdx(@".\inside-base.vhdx"));

            var extracted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Virtual Hard Disks/child-txt.avhdx"] = zipChildTxtParent,
                ["Virtual Hard Disks/child-outside.avhdx"] = zipChildVhdxParent,
                ["Virtual Hard Disks/inside-base.vhdx"] = zipBaseInside,
                ["Virtual Hard Disks/child-valid.avhdx"] = zipChildValid
            };
            var archiveEntries = extracted.Keys.ToDictionary(k => k, _ => 320L * 1024, StringComparer.OrdinalIgnoreCase);
            var zipSession = CreateTestSession(VmImportSourceKind.Zip, VmImportPlacementMode.HostDirectories, zipDiskDir, zipDiskDir, extracted, archiveEntries);

            await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                InvokeAddDiskChainAsync(zipSession, zipChildTxtParent, new(), new()));
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                InvokeAddDiskChainAsync(zipSession, zipChildVhdxParent, new(), new()));

            // Snapshot VMCX in ZIP referencing an existing outside host VHDX must never fall back to host filesystem.
            Assert.Throws<TargetInvocationException>(() =>
                InvokeResolveSourceDiskPath(zipSession, outsideBaseVhdx));

            // Valid internal ZIP differencing chain succeeds.
            var validZipPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var validZipParents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            await InvokeAddDiskChainAsync(zipSession, zipChildValid, validZipPaths, validZipParents);
            Assert.HasCount(2, validZipPaths);
            Assert.AreEqual(zipBaseInside, validZipParents[zipChildValid], ignoreCase: true);

            // 2. Folder HostDirectories session: must block escaping ParentLocator, outside fallback, and NTFS hardlinks
            string folderChildEscaping = Path.Combine(folderSource, "Virtual Hard Disks", "escape.avhdx");
            File.WriteAllBytes(folderChildEscaping, BuildSyntheticVhdx(@"..\..\outside\outside-base.vhdx"));

            var hostCopySession = CreateTestSession(VmImportSourceKind.Folder, VmImportPlacementMode.HostDirectories, folderSource, Path.Combine(workspace, "target-disks"));
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                InvokeAddDiskChainAsync(hostCopySession, folderChildEscaping, new(), new()));

            string resolvedOutside = InvokeResolveSourceDiskPath(hostCopySession, outsideBaseVhdx);
            Assert.AreNotEqual(outsideBaseVhdx, resolvedOutside, ignoreCase: true);
            Assert.IsFalse(File.Exists(resolvedOutside));

            string hardlinkedVhdx = Path.Combine(folderSource, "Virtual Hard Disks", "hardlink.vhdx");
            if (CreateHardLinkW(hardlinkedVhdx, outsideBaseVhdx, 0))
            {
                await Assert.ThrowsExactlyAsync<IOException>(() =>
                    InvokeAddDiskChainAsync(hostCopySession, hardlinkedVhdx, new(), new()));
            }

            // 3. Folder ExistingDirectory (in-place registration, no file copy): allows genuine outside VHDX, rejects non-VHDX and junctions
            var inPlaceSession = CreateTestSession(VmImportSourceKind.Folder, VmImportPlacementMode.ExistingDirectory, folderSource);
            var inPlacePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var inPlaceParents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            await InvokeAddDiskChainAsync(inPlaceSession, folderChildEscaping, inPlacePaths, inPlaceParents);
            Assert.HasCount(2, inPlacePaths);
            Assert.AreEqual(outsideBaseVhdx, inPlaceParents[folderChildEscaping], ignoreCase: true);

            string fakeRenamedVhdx = Path.Combine(outsideDir, "not-really-a-disk.vhdx");
            File.WriteAllText(fakeRenamedVhdx, "plain text pretending to be vhdx");
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                InvokeAddDiskChainAsync(inPlaceSession, fakeRenamedVhdx, new(), new()));
        }
        finally
        {
            SafeDeleteTree(workspace);
        }
    }

    [TestMethod]
    public async Task FolderImportRejectsNtfsJunctionInSourceTreeAndExternalDiskJunction()
    {
        string workspace = Path.Combine(Path.GetTempPath(), "ExHyperV-F5-Junc-" + Guid.NewGuid().ToString("N"));
        string sourceRoot = Path.Combine(workspace, "import-folder");
        string externalVictim = Path.Combine(workspace, "external-victim");
        Directory.CreateDirectory(Path.Combine(sourceRoot, "Virtual Machines"));
        Directory.CreateDirectory(externalVictim);

        try
        {
            string victimVhdx = Path.Combine(externalVictim, "victim.vhdx");
            File.WriteAllBytes(victimVhdx, BuildSyntheticVhdx());

            // Junction inside import source folder must be rejected by PreparePreviewsAsync & EnsureDirectoryTreeNoReparse.
            string junctionInSource = Path.Combine(sourceRoot, "Virtual Hard Disks");
            CreateJunction(junctionInSource, externalVictim);

            Assert.ThrowsExactly<IOException>(() => VmImportService.EnsureDirectoryTreeNoReparse(sourceRoot));

            var previewResult = await VmImportService.PreparePreviewsAsync(sourceRoot, VmImportPlacementMode.HostDirectories);
            await using (previewResult.Batch)
            {
                Assert.IsFalse(previewResult.Success);
            }

            // Even in ExistingDirectory mode, referencing an external VHDX through a Junction directory must be rejected.
            Directory.Delete(junctionInSource, recursive: false);
            string externalJunctionDir = Path.Combine(workspace, "ext-junction");
            CreateJunction(externalJunctionDir, externalVictim);

            var inPlaceSession = CreateTestSession(VmImportSourceKind.Folder, VmImportPlacementMode.ExistingDirectory, sourceRoot);
            string viaJunctionVhdx = Path.Combine(externalJunctionDir, "victim.vhdx");
            await Assert.ThrowsExactlyAsync<IOException>(() =>
                InvokeAddDiskChainAsync(inPlaceSession, viaJunctionVhdx, new(), new()));
        }
        finally
        {
            SafeDeleteTree(workspace);
        }
    }

    [TestMethod]
    public async Task ImportAsync_BlockedUnknownSessionPreservesOutcomeUnknownFailureKind()
    {
        string workspace = Path.Combine(Path.GetTempPath(), "ExHyperV-ImportUnknown-" + Guid.NewGuid().ToString("N"));
        string sourceRoot = Path.Combine(workspace, "import-folder");
        Directory.CreateDirectory(sourceRoot);
        try
        {
            await using var session = CreateTestSession(VmImportSourceKind.Folder, VmImportPlacementMode.HostDirectories, sourceRoot);
            session.CleanupGuard.BlockUnknown();
            Assert.IsTrue(session.OperationStateUnknown);

            var result = await VmImportService.ImportAsync(session, new VmImportOptions(VmImportGuidMode.Preserve));
            Assert.IsFalse(result.Success);
            Assert.IsTrue(result.OperationStateUnknown);
            Assert.IsNotNull(result.Failure);
            Assert.AreEqual(ApiErrorKind.OutcomeUnknown, result.Failure.Kind);

            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "ExHyperV.Core"))) dir = dir.Parent;
            Assert.IsNotNull(dir);
            string importSrc = File.ReadAllText(Path.Combine(dir.FullName, "src", "ExHyperV.Core", "Management", "VirtualMachines", "Instances", "Import", "VmImportService.cs"));
            Assert.Contains("if (session.OperationStateUnknown && failure.Kind != ApiErrorKind.OutcomeUnknown)", importSrc);
        }
        finally
        {
            SafeDeleteTree(workspace);
        }
    }
}
