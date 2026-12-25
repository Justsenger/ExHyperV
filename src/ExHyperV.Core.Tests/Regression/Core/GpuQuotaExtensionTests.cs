using System.Text.Json;
using ExHyperV.Extensions;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class GpuQuotaExtensionTests
{
    private static readonly string PinA = new('a', 64);

    private static string CreateTempGuestRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "exhv-gpu-quota-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "Windows", "System32", "HostDriverStore", "FileRepository"));
        return root;
    }

    private static void DeleteTempGuestRoot(string root)
    {
        if (!Directory.Exists(root)) return;
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            try { File.SetAttributes(file, FileAttributes.Normal); } catch (Exception) { }
        }
        Directory.Delete(root, recursive: true);
    }

    private static ExtensionRawRegistration ValidRegistration(string? image = null) =>
        new(ExtensionFeatures.GpuQuotaSlot, null, null, null, PinA, true,
            DirectoryImage: image ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "TestQuotaExtension", "Provider.exe"),
            DirectorySha256: new string('b', 64));

    private sealed class StubDiscovery(params ExtensionRawRegistration[] slots) : ExtensionSlotDiscovery
    {
        internal override IReadOnlyList<ExtensionSlotRegistration> Discover() => Resolve(slots);
    }

    private sealed class StubTransport(
        Func<ExtensionDirectoryFile, GpuQuotaRequest, CancellationToken, Task<GpuQuotaExecutionResult>> handler)
        : IGpuQuotaExtensionTransport
    {
        internal readonly List<GpuQuotaRequest> Requests = [];

        public Task<GpuQuotaExecutionResult> RunSessionAsync(
            ExtensionDirectoryFile image,
            GpuQuotaRequest request,
            CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return handler(image, request, cancellationToken);
        }
    }

    private static GpuQuotaRequest SampleRequest(GpuQuotaFlow flow = GpuQuotaFlow.Install) => new(
        "op_" + Guid.NewGuid().ToString("N"),
        Guid.NewGuid(),
        flow,
        [
            new GpuQuotaTargetAdapter(@"PCI\VEN_10DE&DEV_1F15", "nvidia", "32.0.16.1742", ["pkg_a.inf_amd64_1111111111111111"]),
            new GpuQuotaTargetAdapter(@"PCI\VEN_8086&DEV_9A49", "intel", "31.0.101.5522", ["pkg_b.inf_amd64_2222222222222222"])
        ],
        [
            new GpuQuotaItem(@"PCI\VEN_10DE&DEV_1F15", "nvidia", 50, 2048, 0),
            new GpuQuotaItem(@"PCI\VEN_8086&DEV_9A49", "intel", 50, 1024)
        ]);

    [TestMethod]
    public async Task AbsentProvider_ReturnsNoneWithZeroProviderCalls()
    {
        string root = CreateTempGuestRoot();
        try
        {
            using var volume = new GuestVolumeFiles(root);
            var transport = new StubTransport((_, _, _) => throw new AssertFailedException("Must not call provider when absent."));
            var coordinator = new GpuQuotaExtensionCoordinator(new StubDiscovery(), transport);

            var result = await coordinator.ExecuteWindowsDriverStepAsync(volume, SampleRequest());
            Assert.AreEqual(GpuQuotaOutcome.None, result.Outcome);
            Assert.IsEmpty(transport.Requests);
        }
        finally { DeleteTempGuestRoot(root); }
    }

    [TestMethod]
    public async Task NotActivated_ReturnsSkippedWithSingleProviderCall()
    {
        string root = CreateTempGuestRoot();
        try
        {
            using var volume = new GuestVolumeFiles(root);
            var transport = new StubTransport((_, req, _) =>
            {
                Assert.AreEqual(volume.Root, req.GuestVolumeRoot);
                return Task.FromResult(new GpuQuotaExecutionResult(GpuQuotaOutcome.Skipped, "denied", DiagnosticId: "EXT-LIC-DENIED"));
            });
            var coordinator = new GpuQuotaExtensionCoordinator(new StubDiscovery(ValidRegistration()), transport);

            var result = await coordinator.ExecuteWindowsDriverStepAsync(volume, SampleRequest());
            Assert.AreEqual(GpuQuotaOutcome.Skipped, result.Outcome);
            Assert.AreEqual("denied", result.Authorization);
            Assert.HasCount(1, transport.Requests);
        }
        finally { DeleteTempGuestRoot(root); }
    }

    [TestMethod]
    public async Task EntitlementUnknown_NeverReportsCompleted()
    {
        string root = CreateTempGuestRoot();
        try
        {
            using var volume = new GuestVolumeFiles(root);
            var transport = new StubTransport((_, _, _) =>
                Task.FromResult(new GpuQuotaExecutionResult(GpuQuotaOutcome.Unconfirmed, "unknown", DiagnosticId: "EXT-LIC-UNKNOWN")));
            var coordinator = new GpuQuotaExtensionCoordinator(new StubDiscovery(ValidRegistration()), transport);

            var result = await coordinator.ExecuteWindowsDriverStepAsync(volume, SampleRequest());
            Assert.AreEqual(GpuQuotaOutcome.Unconfirmed, result.Outcome);
            Assert.AreEqual("unknown", result.Authorization);
            Assert.HasCount(1, transport.Requests);
        }
        finally { DeleteTempGuestRoot(root); }
    }

    [TestMethod]
    public async Task AuthorizedMultipleAdapters_SingleHandoffPassesCoreMountedVolumeRoot()
    {
        string root = CreateTempGuestRoot();
        try
        {
            using var volume = new GuestVolumeFiles(root);
            var transport = new StubTransport((_, req, _) =>
            {
                Assert.AreEqual(volume.Root, req.GuestVolumeRoot);
                Assert.AreEqual("apply", req.Action);
                Assert.HasCount(2, req.Adapters);
                Assert.HasCount(2, req.Quotas);
                return Task.FromResult(new GpuQuotaExecutionResult(
                    GpuQuotaOutcome.Completed, "granted", DeployedCount: 14, VerifiedSha256: true));
            });

            var coordinator = new GpuQuotaExtensionCoordinator(new StubDiscovery(ValidRegistration()), transport);
            var result = await coordinator.ExecuteWindowsDriverStepAsync(volume, SampleRequest());

            Assert.AreEqual(GpuQuotaOutcome.Completed, result.Outcome);
            Assert.IsTrue(result.VerifiedSha256);
            Assert.AreEqual(14, result.DeployedCount);
            Assert.HasCount(1, transport.Requests);
        }
        finally { DeleteTempGuestRoot(root); }
    }

    [TestMethod]
    public async Task DriverUpdateWithOldQuota_DeniedCarriesPreviousQuotaWarning()
    {
        string root = CreateTempGuestRoot();
        try
        {
            using var volume = new GuestVolumeFiles(root);
            var transport = new StubTransport((_, req, _) =>
            {
                Assert.AreEqual(GpuQuotaFlow.Update, req.Flow);
                Assert.AreEqual(volume.Root, req.GuestVolumeRoot);
                return Task.FromResult(new GpuQuotaExecutionResult(
                    GpuQuotaOutcome.Skipped, "denied", PreviousQuotaDetected: true, DiagnosticId: "EXT-LIC-DENIED"));
            });
            var coordinator = new GpuQuotaExtensionCoordinator(new StubDiscovery(ValidRegistration()), transport);

            var result = await coordinator.ExecuteWindowsDriverStepAsync(volume, SampleRequest(GpuQuotaFlow.Update));
            Assert.AreEqual(GpuQuotaOutcome.Skipped, result.Outcome);
            Assert.IsTrue(result.PreviousQuotaDetected);
            Assert.HasCount(1, transport.Requests);
        }
        finally { DeleteTempGuestRoot(root); }
    }

    [TestMethod]
    public async Task ResultLost_ReconcilesByOperationIdWithoutPassingVolumeRootOrRepeatingWrites()
    {
        string root = CreateTempGuestRoot();
        try
        {
            using var volume = new GuestVolumeFiles(root);
            var transport = new StubTransport((_, req, _) =>
            {
                if (req.Action == "apply")
                {
                    Assert.AreEqual(volume.Root, req.GuestVolumeRoot);
                    return Task.FromResult(new GpuQuotaExecutionResult(GpuQuotaOutcome.Unknown, "unknown", DiagnosticId: "EXT-IO-LOST"));
                }
                Assert.AreEqual("reconcile", req.Action);
                Assert.IsNull(req.GuestVolumeRoot);
                return Task.FromResult(new GpuQuotaExecutionResult(GpuQuotaOutcome.Completed, "granted", DeployedCount: 2, VerifiedSha256: true));
            });
            var coordinator = new GpuQuotaExtensionCoordinator(new StubDiscovery(ValidRegistration()), transport);
            var request = SampleRequest();

            var result = await coordinator.ExecuteWindowsDriverStepAsync(volume, request);
            Assert.AreEqual(GpuQuotaOutcome.Completed, result.Outcome);
            Assert.HasCount(2, transport.Requests);
            Assert.AreEqual("apply", transport.Requests[0].Action);
            Assert.AreEqual("reconcile", transport.Requests[1].Action);
            Assert.AreEqual(request.OperationId, transport.Requests[1].OperationId);
        }
        finally { DeleteTempGuestRoot(root); }
    }

    [TestMethod]
    public async Task UntrustedOrInvalidProvider_BlockedWithZeroCallsOrTrustDiagnostic()
    {
        string root = CreateTempGuestRoot();
        try
        {
            using var volume = new GuestVolumeFiles(root);

            var badReg = ValidRegistration(@"C:\Temp\evil.exe");
            var neverCalled = new StubTransport((_, _, _) => throw new AssertFailedException("Must not invoke invalid registration."));
            var blockedInvalid = await new GpuQuotaExtensionCoordinator(new StubDiscovery(badReg), neverCalled)
                .ExecuteWindowsDriverStepAsync(volume, SampleRequest());
            Assert.AreEqual(GpuQuotaOutcome.Blocked, blockedInvalid.Outcome);
            Assert.AreEqual(ExtensionSlotDiscovery.InvalidDiagnostic, blockedInvalid.DiagnosticId);
            Assert.IsEmpty(neverCalled.Requests);

            var untrustedTransport = new StubTransport((_, _, _) => throw new UnauthorizedAccessException("EXT-TRUST-02"));
            var blockedUntrusted = await new GpuQuotaExtensionCoordinator(new StubDiscovery(ValidRegistration()), untrustedTransport)
                .ExecuteWindowsDriverStepAsync(volume, SampleRequest());
            Assert.AreEqual(GpuQuotaOutcome.Blocked, blockedUntrusted.Outcome);
            Assert.AreEqual("EXT-TRUST-02", blockedUntrusted.DiagnosticId);
        }
        finally { DeleteTempGuestRoot(root); }
    }

    [TestMethod]
    public void ParseFinalEnvelope_RejectsUnauthorizedCompletionAndMismatchedOpId()
    {
        using var mismatch = JsonDocument.Parse(
            """{"protocolVersion":1,"final":true,"operationId":"wrong","outcome":"completed","authorization":"granted"}""");
        var r1 = ProcessGpuQuotaExtensionTransport.ParseFinalEnvelope(mismatch.RootElement, "expected");
        Assert.AreEqual(GpuQuotaOutcome.Unknown, r1.Outcome);
        Assert.AreEqual("EXT-OP-MISMATCH", r1.DiagnosticId);

        using var spoofed = JsonDocument.Parse(
            """{"protocolVersion":1,"final":true,"operationId":"op1","outcome":"completed","authorization":"unknown"}""");
        var r2 = ProcessGpuQuotaExtensionTransport.ParseFinalEnvelope(spoofed.RootElement, "op1");
        Assert.AreEqual(GpuQuotaOutcome.Unconfirmed, r2.Outcome);
        Assert.AreEqual("EXT-AUTH-MISMATCH", r2.DiagnosticId);

        using var badTypes = JsonDocument.Parse(
            """{"protocolVersion":"1","final":true,"operationId":123,"outcome":null}""");
        var r3 = ProcessGpuQuotaExtensionTransport.ParseFinalEnvelope(badTypes.RootElement, "op1");
        Assert.AreEqual(GpuQuotaOutcome.Failed, r3.Outcome);
        Assert.AreEqual("EXT-PROTO-01", r3.DiagnosticId);

        using var badFields = JsonDocument.Parse(
            """{"protocolVersion":1,"final":true,"operationId":"op1","outcome":"completed","authorization":"granted","deployedCount":"not-a-number","verifiedSha256":"yes"}""");
        var r4 = ProcessGpuQuotaExtensionTransport.ParseFinalEnvelope(badFields.RootElement, "op1");
        Assert.AreEqual(GpuQuotaOutcome.Completed, r4.Outcome);
        Assert.AreEqual(0, r4.DeployedCount);
        Assert.IsFalse(r4.VerifiedSha256);
    }

    [TestMethod]
    public async Task BoundedReaders_PreventOversizedStdoutAndDrainStderrWithoutTruncationLoss()
    {
        using var oversized = new StringReader(new string('x', 128) + "\n");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ProcessGpuQuotaExtensionTransport.ReadLineBoundedAsync(oversized, 64, CancellationToken.None));

        using var noisyStderr = new StringReader(new string('e', 20000));
        string retained = await ProcessGpuQuotaExtensionTransport.DrainStreamBoundedAsync(noisyStderr, 1024, CancellationToken.None);
        Assert.AreEqual(1024, retained.Length);
        Assert.AreEqual(-1, noisyStderr.Peek());
    }

    [TestMethod]
    public async Task StandaloneAdjustFlow_ValidatesArgumentsAndRoutesAdjustFlow()
    {
        var req = new GpuQuotaRequest(
            "op-adjust-1",
            Guid.NewGuid(),
            GpuQuotaFlow.Adjust,
            [new GpuQuotaTargetAdapter("PCI\\VEN_10DE", "nvidia", "32.0", [])],
            [new GpuQuotaItem("PCI\\VEN_10DE", "nvidia", 50, 2048, MaxEncodeSessions: 2, MaxDecodeSessions: 4)],
            Action: "apply",
            GuestVolumeRoot: @"\\?\Volume{00000000-0000-0000-0000-000000000001}\");

        using var doc = JsonDocument.Parse(ProcessGpuQuotaExtensionTransport.BuildRequestJson(req));
        Assert.AreEqual("adjust", doc.RootElement.GetProperty("flow").GetString());
        Assert.AreEqual("apply", doc.RootElement.GetProperty("action").GetString());
        var firstQuota = doc.RootElement.GetProperty("quotas")[0];
        Assert.AreEqual(2, firstQuota.GetProperty("maxEncodeSessions").GetInt32());
        Assert.AreEqual(2, firstQuota.GetProperty("maxNvencSessions").GetInt32());
        Assert.AreEqual(4, firstQuota.GetProperty("maxDecodeSessions").GetInt32());

        var service = new ExHyperV.Services.VmGpuService(new ExHyperV.Services.VmQueryService());
        var emptyVm = await service.ExecuteStandaloneGpuQuotaByPartitionIdAsync(Guid.Empty, null, req.Quotas);
        Assert.IsFalse(emptyVm.Success);
        Assert.AreEqual(ExHyperV.Tools.ApiErrorKind.InvalidArgument, emptyVm.ErrorKind);

        var fakePartition = new ExHyperV.Models.DiskPartitionInfo(2, 1024UL * 1024 * 1024, ExHyperV.Models.OperatingSystemType.Windows, "Windows")
        {
            DiskPath = @"C:\nonexistent.vhdx",
            ScannedVmId = Guid.NewGuid(),
            ScannedDiskPath = @"C:\nonexistent.vhdx",
            ScannedPhysical = false
        };
        var badAction = await service.ExecuteStandaloneGpuQuotaAsync(fakePartition.ScannedVmId, fakePartition, req.Quotas, action: "bogus");
        Assert.IsFalse(badAction.Success);
        Assert.AreEqual(ExHyperV.Tools.ApiErrorKind.InvalidArgument, badAction.ErrorKind);

        var emptyQuotas = await service.ExecuteStandaloneGpuQuotaAsync(fakePartition.ScannedVmId, fakePartition, [], action: "apply");
        Assert.IsFalse(emptyQuotas.Success);
        Assert.AreEqual(ExHyperV.Tools.ApiErrorKind.InvalidArgument, emptyQuotas.ErrorKind);

        var wrongVm = await service.ExecuteStandaloneGpuQuotaAsync(Guid.NewGuid(), fakePartition, req.Quotas, action: "apply");
        Assert.IsFalse(wrongVm.Success);
        Assert.AreEqual(ExHyperV.Tools.ApiErrorKind.Conflict, wrongVm.ErrorKind);
    }

    [TestMethod]
    public async Task OversizedExtensionStdout_TerminatesRealChildProcessAndMarksWriteOutcomeUnknown()
    {
        static System.Diagnostics.Process StartNoisyChild()
        {
            var process = new System.Diagnostics.Process
            {
                StartInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };
            process.StartInfo.ArgumentList.Add("-NoLogo");
            process.StartInfo.ArgumentList.Add("-NoProfile");
            process.StartInfo.ArgumentList.Add("-NonInteractive");
            process.StartInfo.ArgumentList.Add("-Command");
            process.StartInfo.ArgumentList.Add("1..270 | ForEach-Object { '{}' }; Start-Sleep -Seconds 30");
            Assert.IsTrue(process.Start());
            return process;
        }

        using (var writeChild = StartNoisyChild())
        {
            var writeResult = await ProcessGpuQuotaExtensionTransport.ExecuteStartedProcessAsync(
                writeChild, SampleRequest(), CancellationToken.None);
            Assert.AreEqual(GpuQuotaOutcome.Unknown, writeResult.Outcome);
            Assert.AreEqual("EXT-IO-LOST", writeResult.DiagnosticId);
            Assert.IsTrue(writeChild.WaitForExit(5000), "Oversized write child process must be killed before unmount.");
        }

        using (var probeChild = StartNoisyChild())
        {
            var probeReq = SampleRequest() with { Action = "probe" };
            var probeResult = await ProcessGpuQuotaExtensionTransport.ExecuteStartedProcessAsync(
                probeChild, probeReq, CancellationToken.None);
            Assert.AreEqual(GpuQuotaOutcome.Failed, probeResult.Outcome);
            Assert.AreEqual("EXT-PROTO-ERR", probeResult.DiagnosticId);
            Assert.IsTrue(probeChild.WaitForExit(5000), "Oversized probe child process must be killed immediately.");
        }
    }

    [TestMethod]
    public void SelectStandaloneQuotaPartition_SelectsExactGptGuidAndRejectsAmbiguousPartitionNumber()
    {
        var guidA = Guid.Parse("aaaaaaaa-1111-4111-8111-111111111111");
        var guidB = Guid.Parse("bbbbbbbb-2222-4222-8222-222222222222");
        var gptA = new ExHyperV.Models.DiskPartitionInfo(2, 64UL << 30, ExHyperV.Models.OperatingSystemType.Windows, "Windows")
            { DiskPath = @"D:\VMs\DiskA.vhdx", PartitionGuid = guidA };
        var gptB = new ExHyperV.Models.DiskPartitionInfo(2, 64UL << 30, ExHyperV.Models.OperatingSystemType.Windows, "Windows")
            { DiskPath = @"D:\VMs\DiskB.vhdx", PartitionGuid = guidB };

        var exactB = ExHyperV.Services.VmGpuService.SelectStandaloneWindowsPartition([gptA, gptB], guidB.ToString("D"));
        Assert.AreSame(gptB, exactB.Partition);

        var ambiguousGptNumber = ExHyperV.Services.VmGpuService.SelectStandaloneWindowsPartition([gptA, gptB], "2");
        Assert.IsNull(ambiguousGptNumber.Partition);
        Assert.AreEqual(ExHyperV.Tools.ApiErrorKind.Conflict, ambiguousGptNumber.ErrorKind);

        var mbrA = new ExHyperV.Models.DiskPartitionInfo(2, 64UL << 30, ExHyperV.Models.OperatingSystemType.Windows, "Windows")
            { DiskPath = @"D:\VMs\MbrA.vhdx" };
        var mbrB = new ExHyperV.Models.DiskPartitionInfo(2, 64UL << 30, ExHyperV.Models.OperatingSystemType.Windows, "Windows")
            { DiskPath = @"D:\VMs\MbrB.vhdx" };

        var ambiguousMbr = ExHyperV.Services.VmGpuService.SelectStandaloneWindowsPartition([mbrA, mbrB], "2");
        Assert.IsNull(ambiguousMbr.Partition);
        Assert.AreEqual(ExHyperV.Tools.ApiErrorKind.Conflict, ambiguousMbr.ErrorKind);

        var singleMbr = ExHyperV.Services.VmGpuService.SelectStandaloneWindowsPartition([mbrA], "2");
        Assert.AreSame(mbrA, singleMbr.Partition);
    }

    [TestMethod]
    public void GpuDiskEligibility_RejectsStalePassthroughAndUnnumberedPhysicalDisks()
    {
        Assert.IsTrue(ExHyperV.Services.VmGpuService.IsEligibleGpuDiskAttachment(new ExHyperV.Models.VmStorageAttachment
            { DriveType = "HardDisk", DiskType = "Virtual", PathOrDiskNumber = @"D:\VMs\System.vhdx" }));
        Assert.IsTrue(ExHyperV.Services.VmGpuService.IsEligibleGpuDiskAttachment(new ExHyperV.Models.VmStorageAttachment
            { DriveType = "HardDisk", DiskType = "Physical", DiskNumber = 2, IsPassthroughStale = false }));
        Assert.IsFalse(ExHyperV.Services.VmGpuService.IsEligibleGpuDiskAttachment(new ExHyperV.Models.VmStorageAttachment
            { DriveType = "HardDisk", DiskType = "Physical", DiskNumber = 2, IsPassthroughStale = true }));
        Assert.IsFalse(ExHyperV.Services.VmGpuService.IsEligibleGpuDiskAttachment(new ExHyperV.Models.VmStorageAttachment
            { DriveType = "HardDisk", DiskType = "Physical", DiskNumber = -1, IsPassthroughStale = false }));
        Assert.IsFalse(ExHyperV.Services.VmGpuService.IsEligibleGpuDiskAttachment(new ExHyperV.Models.VmStorageAttachment
            { DriveType = "DvdDrive", DiskType = "Virtual", PathOrDiskNumber = @"D:\ISO\Win.iso" }));
    }
}
