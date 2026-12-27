using System.Text.Json;
using ExHyperV.Extensions;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class GpuCountersExtensionTests
{
    [TestMethod]
    [DataRow("")]
    [DataRow(",\"authorization\":\"denied\"")]
    [DataRow(",\"authorization\":true")]
    public void CompletionRequiresExplicitGrantedAuthorization(string field)
    {
        using var doc = JsonDocument.Parse($$"""{"protocolVersion":1,"operationId":"op","outcome":"completed","installed":true{{field}}}""");
        var result = ProcessGpuCountersExtensionTransport.ParseFinalEnvelope(doc.RootElement, "op");
        Assert.AreEqual(GpuCountersOutcome.Unknown, result.Outcome);
        Assert.IsFalse(result.Installed);
        Assert.AreEqual("EXT-AUTH-MISMATCH", result.DiagnosticId);
    }

    private sealed class StubDiscovery(IReadOnlyList<ExtensionSlotRegistration> slots) : ExtensionSlotDiscovery
    {
        internal override IReadOnlyList<ExtensionSlotRegistration> Discover() => slots;
    }

    private sealed class StubTransport(Func<ExtensionDirectoryFile, GpuCountersRequest, GpuCountersExecutionResult> handler) : IGpuCountersExtensionTransport
    {
        public int Calls { get; private set; }
        public GpuCountersRequest? LastRequest { get; private set; }

        public Task<GpuCountersExecutionResult> RunSessionAsync(
            ExtensionDirectoryFile image,
            GpuCountersRequest request,
            CancellationToken cancellationToken)
        {
            Calls++;
            LastRequest = request;
            return Task.FromResult(handler(image, request));
        }
    }

    [TestMethod]
    public void ExtensionFeatures_MapsLegacyGpuCountersToGpuCountersSlot()
    {
        Assert.AreEqual("gpu-counters", ExtensionFeatures.GpuCountersSlot);
        Assert.AreEqual("gpu.legacy-counters", ExtensionFeatures.LegacyGpuCounters);
        Assert.AreEqual(ExtensionFeatures.GpuCountersSlot, ExtensionFeatures.Owner(ExtensionFeatures.LegacyGpuCounters));
    }

    [TestMethod]
    public void RequestJson_AndFinalEnvelope_RoundTripProtocolV1()
    {
        var req = new GpuCountersRequest(
            OperationId: "op-1234",
            VmId: Guid.Parse("11111111-2222-3333-4444-555555555555"),
            Action: "apply",
            GuestVolumeRoot: @"\\?\Volume{00000000-0000-0000-0000-000000000001}\");

        string json = ProcessGpuCountersExtensionTransport.BuildRequestJson(req);
        using (var doc = JsonDocument.Parse(json))
        {
            Assert.AreEqual(1, doc.RootElement.GetProperty("protocolVersion").GetInt32());
            Assert.AreEqual("apply", doc.RootElement.GetProperty("action").GetString());
            Assert.AreEqual("op-1234", doc.RootElement.GetProperty("operationId").GetString());
            Assert.AreEqual("11111111-2222-3333-4444-555555555555", doc.RootElement.GetProperty("vmId").GetString());
        }

        const string replyJson = """
            {"final":true,"protocolVersion":1,"operationId":"op-1234","outcome":"completed","authorization":"granted","guestBuild":19041,"guestArch":"x64","installed":true,"originalBackedUp":true,"diagnosticId":null,"message":"Deployed"}
            """;
        using var replyDoc = JsonDocument.Parse(replyJson);
        var parsed = ProcessGpuCountersExtensionTransport.ParseFinalEnvelope(replyDoc.RootElement, "op-1234");
        Assert.AreEqual(GpuCountersOutcome.Completed, parsed.Outcome);
        Assert.AreEqual("granted", parsed.Authorization);
        Assert.AreEqual(19041, parsed.GuestBuild);
        Assert.AreEqual("x64", parsed.GuestArch);
        Assert.IsTrue(parsed.Installed);
        Assert.IsTrue(parsed.OriginalBackedUp);
        Assert.IsNull(parsed.DiagnosticId);
    }

    [TestMethod]
    public void ParseFinalEnvelope_RejectsMismatchedOperationId()
    {
        const string replyJson = """
            {"final":true,"protocolVersion":1,"operationId":"other-op","outcome":"completed","authorization":"granted"}
            """;
        using var doc = JsonDocument.Parse(replyJson);
        var parsed = ProcessGpuCountersExtensionTransport.ParseFinalEnvelope(doc.RootElement, "expected-op");
        Assert.AreEqual(GpuCountersOutcome.Unknown, parsed.Outcome);
        Assert.AreEqual("EXT-OP-MISMATCH", parsed.DiagnosticId);
    }

    [TestMethod]
    public async Task Coordinator_ReturnsNone_WhenSlotNotInstalled()
    {
        var coordinator = new GpuCountersExtensionCoordinator(
            new StubDiscovery([]),
            new StubTransport((_, _) => throw new InvalidOperationException("Should not run")));
        using var volume = new GuestVolumeFiles(Path.GetTempPath());
        var result = await coordinator.ExecuteWindowsDriverStepAsync(volume, new GpuCountersRequest("op1", Guid.NewGuid()));
        Assert.AreEqual(GpuCountersOutcome.None, result.Outcome);
    }

    [TestMethod]
    public async Task Coordinator_ReturnsBlocked_WhenSlotInvalid()
    {
        var invalidSlot = new ExtensionSlotRegistration(ExtensionFeatures.GpuCountersSlot, null, ExtensionSlotStatus.Invalid, "EXT-TRUST-01");
        var coordinator = new GpuCountersExtensionCoordinator(
            new StubDiscovery([invalidSlot]),
            new StubTransport((_, _) => throw new InvalidOperationException("Should not run")));
        using var volume = new GuestVolumeFiles(Path.GetTempPath());
        var result = await coordinator.ExecuteWindowsDriverStepAsync(volume, new GpuCountersRequest("op2", Guid.NewGuid()));
        Assert.AreEqual(GpuCountersOutcome.Blocked, result.Outcome);
        Assert.AreEqual("EXT-TRUST-01", result.DiagnosticId);
    }

    [TestMethod]
    public async Task Coordinator_BindsGuestVolumeRoot_AndReturnsSkippedOnBuild26100()
    {
        var dirFile = new ExtensionDirectoryFile(
            @"C:\Program Files\ExHyperV\GpuCounters\ExHyperV.GpuCounters.Host.exe",
            new string('A', 64),
            new string('B', 64));
        var validSlot = new ExtensionSlotRegistration(ExtensionFeatures.GpuCountersSlot, null, ExtensionSlotStatus.Valid, null, dirFile);
        var transport = new StubTransport((_, req) => new GpuCountersExecutionResult(
            GpuCountersOutcome.Skipped, "granted", GuestBuild: 26100, GuestArch: "x64", Installed: false, Message: "Native support"));
        var coordinator = new GpuCountersExtensionCoordinator(new StubDiscovery([validSlot]), transport);
        using var volume = new GuestVolumeFiles(Path.GetTempPath());

        var result = await coordinator.ExecuteWindowsDriverStepAsync(volume, new GpuCountersRequest("op3", Guid.NewGuid(), "apply"));
        Assert.AreEqual(1, transport.Calls);
        Assert.AreEqual(volume.Root, transport.LastRequest?.GuestVolumeRoot);
        Assert.AreEqual(GpuCountersOutcome.Skipped, result.Outcome);
        Assert.AreEqual(26100, result.GuestBuild);
    }

    [TestMethod]
    public async Task StandaloneGpuCounters_ValidatesArgumentsFailClosed()
    {
        var service = new VmGpuService(new VmQueryService());
        var emptyVm = await service.ExecuteStandaloneGpuCountersByPartitionIdAsync(Guid.Empty, null, "apply");
        Assert.IsFalse(emptyVm.Success);
        Assert.AreEqual(ApiErrorKind.InvalidArgument, emptyVm.ErrorKind);

        var fakePartition = new DiskPartitionInfo(1, 50UL * 1024 * 1024 * 1024, OperatingSystemType.Windows, @"C:\fake.vhdx")
        {
            ScannedVmId = Guid.NewGuid(),
            ScannedDiskPath = @"C:\fake.vhdx",
            IsPhysicalDisk = false,
            ScannedPhysical = false
        };
        var badAction = await service.ExecuteStandaloneGpuCountersAsync(fakePartition.ScannedVmId, fakePartition, action: "bogus");
        Assert.IsFalse(badAction.Success);
        Assert.AreEqual(ApiErrorKind.InvalidArgument, badAction.ErrorKind);

        var wrongVm = await service.ExecuteStandaloneGpuCountersAsync(Guid.NewGuid(), fakePartition, action: "apply");
        Assert.IsFalse(wrongVm.Success);
        Assert.AreEqual(ApiErrorKind.Conflict, wrongVm.ErrorKind);
    }

    [TestMethod]
    public void LocalInstalledGpuCountersSlot_PassesExtensionTrustAndDirectoryParse_IfRegistered()
    {
        var discovery = new ExtensionSlotDiscovery();
        var slot = discovery.Discover().FirstOrDefault(s => s.SlotId == ExtensionFeatures.GpuCountersSlot);
        if (slot == null) return;

        Assert.AreEqual(ExtensionSlotStatus.Valid, slot.Status);
        Assert.IsNotNull(slot.DirectoryFile);

        byte[] data = discovery.ReadDirectory(slot.DirectoryFile!);
        var zh = ExtensionDirectory.ParseDirectory(slot, data, "zh-CN", DateTimeOffset.UtcNow, out var iconZh);
        var en = ExtensionDirectory.ParseDirectory(slot, data, "en", DateTimeOffset.UtcNow, out var iconEn);

        // Both locales may use the same product name. The slot and capability identify the extension.
        foreach (var module in new[] { zh, en })
        {
            Assert.AreEqual(ExtensionFeatures.GpuCountersSlot, module.SlotId);
            Assert.AreEqual("ready", module.Service);
            Assert.AreEqual("granted", module.Authorization);
            Assert.IsTrue(module.OnDemand);
            CollectionAssert.Contains(module.Capabilities, ExtensionFeatures.LegacyGpuCounters);
            Assert.IsFalse(string.IsNullOrWhiteSpace(module.Name));
            Assert.IsFalse(string.IsNullOrWhiteSpace(module.Description));
        }
        Assert.IsNotNull(iconZh);
        Assert.IsNotNull(iconEn);
        Assert.IsFalse(zh.Description.Contains(';'));
        Assert.IsFalse(zh.Description.Contains('；'));
        Assert.IsFalse(zh.Description.Contains('·'));
    }
}
