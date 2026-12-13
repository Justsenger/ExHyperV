using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass, TestCategory("Regression")]
public sealed class WriteBoundaryTests
{
    [TestMethod]
    public async Task PurgeRetainsParentOfForeignDiskUnderMsvmDiskDriveDirectory()
    {
        string root = Directory.CreateTempSubdirectory("ExHyperV-PurgeDisk-").FullName;
        try
        {
            const string relativeParent = @"..\parent.vhdx";
            string parent = Path.Combine(root, "parent.vhdx");
            string childDir = Directory.CreateDirectory(Path.Combine(root, "Msvm_DiskDrive_Store")).FullName;
            string foreignChild = Path.Combine(childDir, "child.avhdx");
            File.WriteAllBytes(parent, VmImportSecurityTests.BuildSyntheticVhdx());
            File.WriteAllBytes(foreignChild, VmImportSecurityTests.BuildSyntheticVhdx(relativeParent));
            const string wmiDisk = @"\\host\root\virtualization\v2:Msvm_DiskDrive.DeviceID=""device-id""";
            const string relativeWmiDisk = @"Msvm_DiskDrive.DeviceID=""device-id""";
            const string unknown = "unknown-Msvm_DiskDrive-reference";
            Assert.IsFalse(VmDeleteService.IsPotentialFileBackedDiskPath(wmiDisk));
            Assert.IsFalse(VmDeleteService.IsPotentialFileBackedDiskPath(relativeWmiDisk));

            Task<ApiResponse<string?>> ReadParent(string disk)
                => Task.FromResult(ApiResponse<string?>.Ok(disk == foreignChild ? relativeParent : null));

            var plan = await VmPurgeDiskProtection.EvaluateAsync([parent],
                new[] { foreignChild, wmiDisk }.Where(VmDeleteService.IsPotentialFileBackedDiskPath),
                ReadParent, VmPurgeDiskProtection.IdentifyFile);
            Assert.HasCount(0, plan.Deletable);
            CollectionAssert.AreEqual(new[] { parent }, plan.Shared.ToArray());

            var uncertain = await VmPurgeDiskProtection.EvaluateAsync([parent],
                new[] { unknown }.Where(VmDeleteService.IsPotentialFileBackedDiskPath),
                ReadParent, VmPurgeDiskProtection.IdentifyFile);
            Assert.HasCount(0, uncertain.Deletable);
            CollectionAssert.AreEqual(new[] { parent }, uncertain.Uncertain.ToArray());
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public async Task PendingAndCancelledPowerRequestsRemainUnknown()
    {
        var pending = new TaskCompletionSource<ApiResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.AreEqual(ApiErrorKind.OutcomeUnknown,
            (await VmPowerService.WaitForTurnOffRequestAsync(pending.Task, TimeSpan.Zero)).ErrorKind);
        pending.SetResult(ApiResponse.Ok());
        foreach (var kind in new[] { ApiErrorKind.Cancelled, ApiErrorKind.OutcomeUnknown })
            Assert.AreEqual(ApiErrorKind.OutcomeUnknown, (await VmPowerService.WaitForTurnOffRequestAsync(
                Task.FromResult(ApiResponse.Fail("waiting", kind: kind)), TimeSpan.FromSeconds(1))).ErrorKind);
    }

    [TestMethod]
    public async Task ForceTurnOffTerminatesWorkerWhenRequestTimesOutOrStaysRunning()
    {
        Guid vmId = Guid.NewGuid();
        var pending = new TaskCompletionSource<ApiResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool cancelled = false;
        int terminatedPid = 0;
        var timedOutResult = await VmPowerService.ForceTurnOffAsync(
            vmId,
            ct => { ct.Register(() => cancelled = true); return pending.Task; },
            _ => Task.FromResult(false),
            () => Task.FromResult<VmPowerService.VmRuntimeState?>(new(2, 4321)),
            (pid, requireMatch) => { terminatedPid = pid; Assert.IsTrue(requireMatch); return Task.FromResult(ApiResponse.Ok()); },
            TimeSpan.FromMilliseconds(20));
        Assert.IsTrue(timedOutResult.Success);
        Assert.IsTrue(cancelled);
        Assert.AreEqual(4321, terminatedPid);

        terminatedPid = 0;
        var lingeringResult = await VmPowerService.ForceTurnOffAsync(
            vmId,
            _ => Task.FromResult(ApiResponse.Ok()),
            _ => Task.FromResult(false),
            () => Task.FromResult<VmPowerService.VmRuntimeState?>(new(2, 9876)),
            (pid, _) => { terminatedPid = pid; return Task.FromResult(ApiResponse.Ok()); },
            TimeSpan.FromSeconds(1));
        Assert.IsTrue(lingeringResult.Success);
        Assert.AreEqual(9876, terminatedPid);

        bool touchedRuntime = false;
        var deniedResult = await VmPowerService.ForceTurnOffAsync(
            vmId,
            _ => Task.FromResult(ApiResponse.Fail("denied", kind: ApiErrorKind.AccessDenied)),
            _ => Task.FromResult(false),
            () => { touchedRuntime = true; return Task.FromResult<VmPowerService.VmRuntimeState?>(new(2, 1111)); },
            (_, _) => { touchedRuntime = true; return Task.FromResult(ApiResponse.Ok()); },
            TimeSpan.FromSeconds(1));
        Assert.AreEqual(ApiErrorKind.AccessDenied, deniedResult.ErrorKind);
        Assert.IsFalse(touchedRuntime);
    }

    [TestMethod]
    public void SnapshotRequiresOneSettledCreatedObject()
    {
        Assert.IsTrue(VmCheckpointService.ConfirmSnapshotReceipt(new(ApiResponse.Ok(), ["snapshot"], false)).Success);
        foreach (var receipt in new WmiCreationResult[] { new(ApiResponse.Ok(), [], false),
                     new(ApiResponse.Ok(), ["a", "b"], false), new(ApiResponse.Ok(), ["snapshot"], true) })
            Assert.AreEqual(ApiErrorKind.OutcomeUnknown, VmCheckpointService.ConfirmSnapshotReceipt(receipt).ErrorKind);
    }

    [TestMethod]
    public void InvalidDriverMapsCannotBeMergedAsEmptyMaps()
    {
        foreach (string text in new[] { "", "{", "null", "[]", "{\"a\":\"1\",\"A\":\"2\"}", "{\"a\":null}" })
        {
            try
            {
                VmMetadataService.ParseGpuDriversMap(new Dictionary<string, string> { [VmMetadataService.GpuDriversKey] = text });
                Assert.Fail("Unexpected acceptance: " + text);
            }
            catch (Exception e) when (e is InvalidDataException or System.Text.Json.JsonException) { }
        }
        foreach (string badConsole in new[] { "", "{", "null", "[]", "{\"Clipboard\":\"true\"}", "{\"Clipboard\":1}", "{\"Clipboard\":true,\"clipboard\":false}" })
        {
            try
            {
                VmMetadataService.ParseConsoleFeatures(new Dictionary<string, string> { [VmMetadataService.ConsoleFeaturesKey] = badConsole });
                Assert.Fail("Unexpected acceptance: " + badConsole);
            }
            catch (Exception e) when (e is InvalidDataException or System.Text.Json.JsonException) { }
        }
        Assert.AreEqual(new VmConsoleFeatures(true, true, true), VmMetadataService.ParseConsoleFeatures(null));
        Assert.AreEqual(new VmConsoleFeatures(false, true, false), VmMetadataService.ParseConsoleFeatures(
            new Dictionary<string, string> { [VmMetadataService.ConsoleFeaturesKey] = "{\"Clipboard\":false,\"AudioInput\":false}" }));
    }

    [TestMethod, DataRow(false), DataRow(true)]
    public async Task EnhancedFeaturesPreserveMetadataAccessErrors(bool write)
    {
        var id = Guid.NewGuid();
        using var hook = WmiApi.UseQuerySource((_, _) =>
            new(new(ApiErrorKind.AccessDenied, 5, ApiErrorSource.Wmi, "denied")));
        if (write)
        {
            var result = await VmConsoleSupportService.SetEnhancedFeaturesAsync(id, false, true, false);
            Assert.AreEqual((false, ApiErrorKind.AccessDenied, 5, ApiErrorSource.Wmi),
                (result.Success, result.ErrorKind, result.Code, result.ErrorSource));
        }
        else
        {
            var result = await VmConsoleSupportService.GetEnhancedFeaturesAsync(id);
            Assert.AreEqual((false, ApiErrorKind.AccessDenied, 5, ApiErrorSource.Wmi),
                (result.Success, result.ErrorKind, result.Code, result.ErrorSource));
        }
    }

    [TestMethod]
    public async Task NetworkAndGpuMetadataUseTheVmWriteLockBeforeReading()
    {
        Guid id = Guid.NewGuid();
        int reads = 0;
        using var hook = WmiApi.UseQuerySource((_, _) =>
        {
            HostResourceLock.AssertHeld(VmSettingsWriteLock.Resource(id));
            Interlocked.Increment(ref reads);
            return new(new(ApiErrorKind.AccessDenied, 5, ApiErrorSource.Wmi, "probe"));
        });
        var adapter = new VmNetworkAdapter { Id = $"Microsoft:{id:D}\\{Guid.NewGuid():D}" };
        Assert.AreEqual(ApiErrorKind.AccessDenied, (await VmNetworkService.ApplySecuritySettingsAsync(id, adapter,
            [nameof(adapter.DhcpGuardEnabled)])).ErrorKind);
        var combined = await VmNetworkService.ApplySecurityAndOffloadSettingsWithResultAsync(id, adapter,
            [nameof(adapter.DhcpGuardEnabled), nameof(adapter.SriovEnabled)]);
        Assert.AreEqual(ApiErrorKind.AccessDenied, combined.Failure?.Kind);
        Assert.AreEqual(ApiErrorKind.AccessDenied, (await VmMetadataService.UpsertGpuDriverVersionsAsync(id, [("a", "1")])).ErrorKind);
        Assert.AreEqual(ApiErrorKind.AccessDenied, (await VmConsoleSupportService.SetEnhancedFeaturesAsync(id, false, true, false)).ErrorKind);
        Assert.AreEqual(4, reads);
    }

    [TestMethod]
    public void CopyRemainsInTheSelectedRootAndRejectsAmbiguousVolumePaths()
    {
        string root = Path.Combine(Path.GetTempPath(), "ExHyperV-Volume-" + Guid.NewGuid().ToString("N"));
        string guest = Directory.CreateDirectory(Path.Combine(root, "guest")).FullName;
        try
        {
            string source = Path.Combine(root, "source");
            File.WriteAllText(source, "payload");
            using var volume = new GuestVolumeFiles(guest);
            string target = Path.Combine(guest, "nested", "target");
            volume.CopyFile(source, target, readOnly: false);
            Assert.AreEqual("payload", File.ReadAllText(target));
            Assert.ThrowsExactly<GuestVolumeBoundaryException>(() => volume.CopyFile(source, Path.Combine(guest, "..", "outside"), false));
            Assert.IsFalse(File.Exists(Path.Combine(root, "outside")));
            string id = @"\\?\Volume{" + Guid.NewGuid().ToString("D") + @"}\";
            Assert.AreEqual(id, GuestVolumeFiles.PartitionVolume([@"Z:\", id], 'Z'));
            Assert.ThrowsExactly<GuestVolumeBoundaryException>(() => GuestVolumeFiles.PartitionVolume([@"Y:\", id], 'Z'));
            Assert.AreEqual(id, GuestVolumeFiles.PartitionVolume([@"Z:\", @"D:\Mount\", id, id], 'Z'));
            Assert.AreEqual(id, GuestVolumeFiles.PartitionVolume([@"Z:\", id, id.ToUpperInvariant()], 'Z'));
            Assert.ThrowsExactly<GuestVolumeBoundaryException>(() => GuestVolumeFiles.PartitionVolume([@"Z:\"], 'Z'));
            string other = @"\\?\Volume{" + Guid.NewGuid().ToString("D") + @"}\";
            Assert.ThrowsExactly<GuestVolumeBoundaryException>(() => GuestVolumeFiles.PartitionVolume([@"Z:\", id, other], 'Z'));
        }
        finally { Directory.Delete(root, true); }
    }
    [TestMethod]
    public async Task GpuRemovalUsesFreshInventoryAndPreservesBothStepResults()
    {
        var remaining = new List<(string Id, string InstancePath)> { ("new", "gpu") };
        int cleared = 0;
        Task<ApiResponse> Clear(string key)
        {
            Assert.AreEqual("GPU", key);
            cleared++;
            return Task.FromResult(WmiJobWaiter.Unknown("metadata pending"));
        }
        Task<ApiResponse> Finish() => VmGpuService.FinishRemovalAsync("old", "gpu", () => Task.FromResult((true, remaining)), Clear);
        Assert.IsTrue((await Finish()).Success);
        remaining.Clear();
        remaining.Add(("new", ""));
        Assert.AreEqual(ApiErrorKind.CleanupRequired, (await Finish()).ErrorKind);
        Assert.AreEqual(0, cleared);
        remaining.Clear();
        var result = await Finish();
        Assert.AreEqual(ApiErrorKind.OutcomeUnknown, result.ErrorKind);
        Assert.AreEqual(OperationStepState.Succeeded, result.Steps[0].State);
        Assert.AreEqual(OperationStepState.OutcomeUnknown, result.Steps[1].State);
        Assert.AreEqual(1, cleared);
    }

    [TestMethod]
    public void JunctionIsRejectedByGuestWritesAndByIsoSource()
    {
        string root = Path.Combine(Path.GetTempPath(), "ExHyperV-Junction-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string link = Path.Combine(root, "junction");
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "regular"));
            var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
            { Arguments = "/d /c mklink /j junction regular", WorkingDirectory = root, CreateNoWindow = true, UseShellExecute = false };
            using var command = System.Diagnostics.Process.Start(start)!;
            command.WaitForExit();
            Assert.AreEqual(0, command.ExitCode);
            using var guest = new GuestVolumeFiles(root);
            var files = new GpuDeploymentFileOperations(guest, _ => { });
            Assert.ThrowsExactly<GuestVolumeBoundaryException>(() => files.PrepareDirectory(link));
            Assert.ThrowsExactly<GuestVolumeBoundaryException>(() => files.ReplaceWithLink(Path.Combine(link, "new"), "guest", false));
            Assert.ThrowsExactly<GuestVolumeBoundaryException>(() => files.ReplaceWithCopy("unused", Path.Combine(link, "copied"), false));
            string selfFile = Path.Combine(root, "self.dll");
            File.WriteAllText(selfFile, "self");
            Assert.ThrowsExactly<GuestVolumeBoundaryException>(() => files.ReplaceWithCopy(selfFile, selfFile, true));
            Assert.ThrowsExactly<System.ComponentModel.Win32Exception>(() => files.ReplaceWithCopy(Path.Combine(root, "missing.dll"), selfFile, true));
            Assert.AreEqual("self", File.ReadAllText(selfFile));
            Assert.ThrowsExactly<GuestVolumeBoundaryException>(() => guest.CopyFile("unused", Path.Combine(link, "file"), false));
            Assert.ThrowsExactly<IOException>(() => IsoBuilderService.BuildUdfIso(link, Path.Combine(root, "out.iso"), "TEST"));
            Assert.IsEmpty(Directory.GetFileSystemEntries(Path.Combine(root, "regular")));
        }
        finally
        {
            if (Directory.Exists(link)) Directory.Delete(link);
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void GuestCopyAndStagingReplaceHardlinkedLeafWithoutMutatingSibling()
    {
        string root = Path.Combine(Path.GetTempPath(), "ExHyperV-Hardlink-" + Guid.NewGuid().ToString("N"));
        string guest = Directory.CreateDirectory(Path.Combine(root, "guest")).FullName;
        string sys32 = Directory.CreateDirectory(Path.Combine(guest, "Windows", "System32")).FullName;
        string repoPkg = Directory.CreateDirectory(Path.Combine(sys32, "HostDriverStore", "FileRepository", "pkg_old")).FullName;
        try
        {
            string source = Path.Combine(root, "source.dll");
            File.WriteAllText(source, "updated-payload");

            string twin = Path.Combine(guest, "twin.dll");
            string linkedCopyTarget = Path.Combine(repoPkg, "drv.dll");
            File.WriteAllText(twin, "original-twin");
            var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
            { Arguments = $"/d /c mklink /H \"{linkedCopyTarget}\" \"{twin}\"", CreateNoWindow = true, UseShellExecute = false };
            using (var cmd = System.Diagnostics.Process.Start(start)!) { cmd.WaitForExit(); Assert.AreEqual(0, cmd.ExitCode); }
            File.SetAttributes(twin, FileAttributes.ReadOnly);

            using var volume = new GuestVolumeFiles(guest);
            volume.CopyFile(source, linkedCopyTarget, readOnly: true);
            Assert.AreEqual("updated-payload", File.ReadAllText(linkedCopyTarget));
            Assert.AreEqual("original-twin", File.ReadAllText(twin));
            Assert.IsTrue(File.GetAttributes(twin).HasFlag(FileAttributes.ReadOnly));

            // Staging and deleting a WinSxS-style hardlinked DLL leaves its sibling untouched.
            string vulkan = Path.Combine(sys32, "vulkan-1.dll");
            var hlStart = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
            { Arguments = $"/d /c mklink /H \"{vulkan}\" \"{twin}\"", CreateNoWindow = true, UseShellExecute = false };
            using (var cmd = System.Diagnostics.Process.Start(hlStart)!) { cmd.WaitForExit(); Assert.AreEqual(0, cmd.ExitCode); }

            string backup = vulkan + ".backup";
            string identity = volume.StageExistingLeafForReplacement(vulkan, backup);
            Assert.IsFalse(File.Exists(vulkan));
            Assert.IsTrue(File.Exists(backup));
            volume.RestoreStagedLeaf(backup, vulkan, identity);
            Assert.IsTrue(File.Exists(vulkan));
            identity = volume.StageExistingLeafForReplacement(vulkan, backup);
            volume.DeleteStagedLeaf(backup, identity);
            Assert.IsFalse(File.Exists(backup));
            Assert.AreEqual("original-twin", File.ReadAllText(twin));

            // Confirmed HostDriverStore link validation permits upgrading old driver links while rejecting escapes.
            string linkTargetOld = @"C:\Windows\System32\HostDriverStore\FileRepository\pkg_old\drv.dll";
            Assert.IsTrue(VmGpuService.IsConfirmedHostDriverLinkTarget(vulkan, linkTargetOld, guest));
            Assert.IsTrue(VmGpuService.IsConfirmedHostDriverLinkTarget(vulkan, @"HostDriverStore\FileRepository\pkg_old\drv.dll", guest));
            Assert.IsFalse(VmGpuService.IsConfirmedHostDriverLinkTarget(vulkan, @"C:\Windows\System32\evil.dll", guest));
            Assert.IsFalse(VmGpuService.IsConfirmedHostDriverLinkTarget(vulkan, @"..\outside.dll", guest));
        }
        finally
        {
            string twinPath = Path.Combine(guest, "twin.dll");
            if (File.Exists(twinPath)) File.SetAttributes(twinPath, FileAttributes.Normal);
            string drvPath = Path.Combine(repoPkg, "drv.dll");
            if (File.Exists(drvPath)) File.SetAttributes(drvPath, FileAttributes.Normal);
            Directory.Delete(root, true);
        }
    }
    [TestMethod]
    public void GuardianIdentityBindsBothCertificatesFromTheSameMetadataElement()
    {
        using var key = System.Security.Cryptography.ECDsa.Create();
        byte[] Cert(string subject)
        {
            var request = new System.Security.Cryptography.X509Certificates.CertificateRequest(subject, key,
                System.Security.Cryptography.HashAlgorithmName.SHA256);
            using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            return cert.RawData;
        }
        var signing = Cert("CN=Signing");
        var encryption = Cert("CN=Encryption");
        string xml = $"""
            <Metadata xmlns="http://schemas.microsoft.com/kps/2014/07"><GuardianInformation>
            <SigningCertificate>{Convert.ToBase64String(signing)}</SigningCertificate>
            <EncryptionCertificate>{Convert.ToBase64String(encryption)}</EncryptionCertificate>
            </GuardianInformation></Metadata>
            """;
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(xml));
        var pair = HgsGuardians.ReadGuardianIdentity(stream);
        Assert.IsTrue(HgsGuardians.MatchesPair(pair, signing, encryption));
        Assert.IsFalse(HgsGuardians.MatchesPair(pair, signing, signing));
    }

    [TestMethod]
    public async Task FreeRdpHostCursorSendsModeAndRelaysCursorChangesAsync()
    {
        var cursors = new List<ConsoleCursor?>();
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new HostCursorFakeBackend(callback =>
        {
            byte[] pixels = Enumerable.Range(1, 16).Select(static i => (byte)i).ToArray();
            callback(11, pixels, 2u | (2u << 16), 1u | (0u << 16));
            callback(11, [], 0u, 0u);
        });
        await using var connection = new FreeRdpConsoleConnection(new() { VmId = Guid.NewGuid(), HostCursor = true }, true, backend);
        connection.Video.CursorChanged += cursor => cursors.Add(cursor);
        connection.Disconnected += _ => disconnected.TrySetResult();

        connection.Start();
        await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.IsTrue(backend.SentCommands.Any(static entry => entry.Kind == 8 && entry.Data.SequenceEqual(new byte[] { 1, 0, 0, 0 })));
        Assert.HasCount(2, cursors);
        Assert.IsNotNull(cursors[0]);
        Assert.AreEqual(2, cursors[0]!.Width);
        Assert.AreEqual(2, cursors[0]!.Height);
        Assert.AreEqual(1, cursors[0]!.HotX);
        Assert.AreEqual(0, cursors[0]!.HotY);
        Assert.AreEqual(16, cursors[0]!.Pixels.Length);
        Assert.IsNull(cursors[1]);
    }

    private sealed class HostCursorFakeBackend(Action<Action<uint, byte[], uint, uint>> onRun) : IConsoleNativeBackend, IConsoleNativeConnection
    {
        private Action<uint, byte[], uint, uint>? callback;
        public List<(uint Kind, byte[] Data)> SentCommands { get; } = [];

        public IConsoleNativeConnection Create(ConsoleConnectionOptions options, Action<uint, byte[], uint, uint> callback, Action<ConsoleFrame> frameCallback)
        {
            this.callback = callback;
            return this;
        }

        public uint Run()
        {
            onRun(callback!);
            return 0;
        }

        public void Stop() { }

        public bool Send(uint kind, ReadOnlySpan<byte> payload)
        {
            SentCommands.Add((kind, payload.ToArray()));
            return true;
        }

        public void Dispose() { }
    }

    [TestMethod]
    public async Task VmSettingsMutationsAndCheckpointOpsAcquireWriteLockAndPreserveOrder()
    {
        string coreRoot = FindCoreRoot();

        AssertLockInMethod(Path.Combine(coreRoot, "Management", "VirtualMachines", "Boot", "VmBootService.cs"),
            "SetBootNumLockAsync(Guid vmId", "VmSettingsWriteLock.RunAsync");
        AssertLockInMethod(Path.Combine(coreRoot, "Management", "VirtualMachines", "Display", "VmDisplaySettingsService.cs"),
            "SetResolutionAsync(Guid vmId", "VmSettingsWriteLock.RunAsync");

        string networkPath = Path.Combine(coreRoot, "Management", "VirtualMachines", "Network", "VmNetworkService.cs");
        AssertLockInMethod(networkPath, "public static async Task<ApiResponse> UpdateConnectionAsync(", "VmSettingsWriteLock.RunAsync");
        AssertLockInMethod(networkPath, "public static async Task<ApiResponse> SetMacAddressAsync(", "VmSettingsWriteLock.RunAsync");

        string pciePath = Path.Combine(coreRoot, "Management", "VirtualMachines", "Pcie", "VmPcieService.cs");
        AssertLockInMethod(pciePath, "public static async Task<ApiResponse> SetSystemSettingsAsync(", "VmSettingsWriteLock.RunAsync");
        AssertLockInMethod(pciePath, "public static async Task<ApiResponse> SetDeviceModeAsync(", "VmSettingsWriteLock.RunAsync");
        AssertLockInMethod(pciePath, "public static async Task<ApiResponse> SetBootPciExpressAsync(", "VmSettingsWriteLock.RunAsync");

        string cpPath = Path.Combine(coreRoot, "Management", "VirtualMachines", "Checkpoints", "VmCheckpointService.cs");
        AssertLockInMethod(cpPath, "MountHistoricalDiskAsync(", "RunLockedCheckpointOperationAsync");
        AssertLockInMethod(cpPath, "DismountHistoricalDiskAsync(", "RunLockedCheckpointOperationAsync");
        AssertLockInMethod(cpPath, "RenameSnapshotAsync(", "RunLockedCheckpointOperationAsync");
        AssertLockInMethod(cpPath, "DeleteSnapshotAsync(", "RunLockedCheckpointOperationAsync");
        AssertLockInMethod(cpPath, "MergeSnapshotAsync(", "RunLockedCheckpointOperationAsync");
        AssertLockInMethod(cpPath, "ApplySnapshotAsync(", "VmSettingsWriteLock.RunAsync");

        // HostResourceLock enforces strictly ascending resource acquisition (e.g. disk:image:* before vm:settings:*).
        string tempImage = Path.Combine(Path.GetTempPath(), $"exhyperv-order-{Guid.NewGuid():N}.vhdx");
        File.WriteAllBytes(tempImage, []);
        try
        {
            string lower = HostDiskResource.Image(tempImage);
            string higher = VmSettingsWriteLock.Resource(Guid.NewGuid());
            Assert.IsLessThan(0, StringComparer.Ordinal.Compare(lower, higher));

            await HostResourceLock.RunAsync(lower, async () =>
            {
                await HostResourceLock.RunAsync(higher, async () =>
                {
                    await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
                        HostResourceLock.RunAsync(lower, () => Task.FromResult(true)));
                    return true;
                });
                return true;
            });
        }
        finally
        {
            if (File.Exists(tempImage)) File.Delete(tempImage);
        }

        static void AssertLockInMethod(string filePath, string signatureStart, string expectedToken)
        {
            string src = File.ReadAllText(filePath);
            int start = src.IndexOf(signatureStart, StringComparison.Ordinal);
            Assert.IsGreaterThanOrEqualTo(0, start, $"Missing {signatureStart} in {filePath}");
            string tail = src.Substring(start, Math.Min(1500, src.Length - start));
            Assert.Contains(expectedToken, tail, $"{filePath} -> {signatureStart} missing {expectedToken}");
        }

        static string FindCoreRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                string candidate = Path.Combine(dir.FullName, "src", "ExHyperV.Core");
                if (Directory.Exists(candidate)) return candidate;
                dir = dir.Parent;
            }
            throw new DirectoryNotFoundException("ExHyperV.Core source directory not found.");
        }
    }

    [TestMethod]
    public async Task PurgeAndConfigurationRestoreRejectReparsePointsAndPreserveExternalTargetsAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "ExHyperV-PurgeReparse-" + Guid.NewGuid().ToString("N"));
        string outsideDir = Directory.CreateDirectory(Path.Combine(root, "outside")).FullName;
        string outsideSecret = Path.Combine(outsideDir, "keep.txt");
        string configRoot = Directory.CreateDirectory(Path.Combine(root, "vm-config")).FullName;
        Guid vmId = Guid.NewGuid();
        string vmIdText = vmId.ToString("D");
        string vmStateDir = Directory.CreateDirectory(Path.Combine(configRoot, "Virtual Machines", vmIdText)).FullName;
        string junctionInConfig = Path.Combine(vmStateDir, "linked-outside");
        string packageDir = Directory.CreateDirectory(Path.Combine(root, "package")).FullName;
        string vmcxSource = Path.Combine(packageDir, vmIdText + ".vmcx");
        string recoveryJunctionRoot = Directory.CreateDirectory(Path.Combine(root, "recovery-tmp")).FullName;
        string junctionInRecovery = Path.Combine(recoveryJunctionRoot, "linked-outside");
        try
        {
            await File.WriteAllTextAsync(outsideSecret, "must-remain-intact");
            await File.WriteAllTextAsync(vmcxSource, "minimal-vmcx-marker");

            foreach (string link in new[] { junctionInConfig, junctionInRecovery })
            {
                var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
                { Arguments = $"/d /c mklink /J \"{link}\" \"{outsideDir}\"", CreateNoWindow = true, UseShellExecute = false };
                using var cmd = System.Diagnostics.Process.Start(start)!;
                cmd.WaitForExit();
                Assert.AreEqual(0, cmd.ExitCode);
            }

            var safeConfig = VmPurgeFileSafety.Collect([configRoot], [vmIdText], VmPurgeDiskProtection.IdentifyFile);
            Assert.IsTrue(safeConfig.Retained.Count > 0);

            await Assert.ThrowsAsync<IOException>(() =>
                VmDeleteService.RestoreConfigurationPackageAsync(packageDir, configRoot, vmId, safeConfig));

            string cleanConfig = Directory.CreateDirectory(Path.Combine(root, "clean-config")).FullName;
            string symlinkPackageDir = Directory.CreateDirectory(Path.Combine(root, "pkg-with-junction")).FullName;
            string pkgJunction = Path.Combine(symlinkPackageDir, "sub");
            try
            {
                var pkgStart = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
                { Arguments = $"/d /c mklink /J \"{pkgJunction}\" \"{outsideDir}\"", CreateNoWindow = true, UseShellExecute = false };
                using var cmd = System.Diagnostics.Process.Start(pkgStart)!;
                cmd.WaitForExit();
                Assert.AreEqual(0, cmd.ExitCode);

                var cleanSafe = VmPurgeFileSafety.Collect([cleanConfig], [vmIdText], VmPurgeDiskProtection.IdentifyFile);
                await Assert.ThrowsAsync<IOException>(() =>
                    VmDeleteService.RestoreConfigurationPackageAsync(symlinkPackageDir, cleanConfig, vmId, cleanSafe));
            }
            finally
            {
                if (Directory.Exists(pkgJunction)) Directory.Delete(pkgJunction);
            }

            Assert.IsFalse(await VmPurgeFileSafety.DeleteDirectoryTreeNoReparseAsync(recoveryJunctionRoot));
            Assert.IsTrue(File.Exists(outsideSecret));
            Assert.AreEqual("must-remain-intact", await File.ReadAllTextAsync(outsideSecret));

            var cleanConfigSafe = VmPurgeFileSafety.Collect([cleanConfig], [vmIdText], VmPurgeDiskProtection.IdentifyFile);
            await VmDeleteService.RestoreConfigurationPackageAsync(packageDir, cleanConfig, vmId, cleanConfigSafe);
            Assert.IsTrue(File.Exists(Path.Combine(cleanConfig, vmIdText + ".vmcx")));
        }
        finally
        {
            foreach (string link in new[] { junctionInConfig, junctionInRecovery })
                if (Directory.Exists(link)) Directory.Delete(link);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
