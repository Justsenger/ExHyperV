using System.Runtime.InteropServices;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class HyperVDiagnosticsTests
{
    [TestMethod]
    public void OnlyPhysicalRootIsActiveAndKernelRoleWinsOverCpuId()
    {
        foreach (var arch in new[] { Architecture.X64, Architecture.Arm64 })
        foreach (var role in Enum.GetValues<HypervisorPartitionRole>())
        {
            var observed = HypervisorPlatformInfo.ReadRole(new(role, 0, 0, arch), arch, true,
                () => throw new AssertFailedException(), () => throw new AssertFailedException());
            Assert.AreEqual(role, observed);
            Assert.AreEqual(role == HypervisorPartitionRole.HyperVRoot, HypervisorPlatformInfo.IsRootPartition(observed));
        }
    }

    [TestMethod]
    public void MissingKernelDetailAllowsOnlyNativeX64CpuIdFallback()
    {
        static bool? Active(Architecture arch, bool supported, bool present, bool root) =>
            HypervisorPlatformInfo.IsRootPartition(HypervisorPlatformInfo.ReadRole(null, arch, supported, () => present, () => root));
        Assert.IsNull(Active(Architecture.Arm64, true, true, true));
        Assert.IsNull(Active(Architecture.X64, false, true, true));
        Assert.AreEqual(false, Active(Architecture.X64, true, false, true));
        Assert.AreEqual(false, Active(Architecture.X64, true, true, false));
        Assert.AreEqual(true, Active(Architecture.X64, true, true, true));
    }

    [TestMethod]
    public void Arm64VirtualizationQueriesFirmwareOnlyOnBareMetal()
    {
        static bool Forbidden() => throw new AssertFailedException();
        Assert.IsTrue(HyperVHostService.IsVirtualizationEnabled(HypervisorPartitionRole.HyperVRoot, Forbidden));
        Assert.IsTrue(HyperVHostService.IsVirtualizationEnabled(HypervisorPartitionRole.NestedL1Guest, Forbidden));
        Assert.IsFalse(HyperVHostService.IsVirtualizationEnabled(HypervisorPartitionRole.GuestOrOtherHypervisor, Forbidden));
        Assert.IsFalse(HyperVHostService.IsVirtualizationEnabled(null, Forbidden));
        Assert.IsFalse(HyperVHostService.IsVirtualizationEnabled(HypervisorPartitionRole.NoHypervisor, () => false));
        Assert.IsTrue(HyperVHostService.IsVirtualizationEnabled(HypervisorPartitionRole.NoHypervisor, () => true));
    }

    [TestMethod]
    public void X64GuestRequiresExposedVirtualizationExtensions()
    {
        const HypervisorPartitionRole guest = HypervisorPartitionRole.GuestOrOtherHypervisor;
        Assert.IsFalse(HyperVHostService.IsVirtualizationEnabled(guest, () => true, () => false));
        Assert.IsTrue(HyperVHostService.IsVirtualizationEnabled(guest, () => false, () => true));
    }

    [TestMethod]
    [DataRow(true, HyperVCheckStage.Vmms)]
    [DataRow(false, HyperVCheckStage.Hypervisor)]
    public async Task Arm64ChecksForEnablePathWithoutChangingRuntimeState(bool present, HyperVCheckStage stage)
    {
        var backend = new DiagnosticsBackend
        {
            Hypervisor = () => Task.FromResult<bool?>(present),
            Service = () => Task.FromResult<VmmsServiceInfo?>(null)
        };
        var status = await HyperVEnvironmentInspector.GetAsync(backend, TimeSpan.FromSeconds(1));
        Assert.IsFalse(status.IsReady);
        Assert.AreEqual(stage, status.FirstIssue!.Stage);
        Assert.AreEqual(0, backend.WmiReads);
        Assert.AreSame(status, await HyperVEnvironmentInspector.CheckEnableSupportAsync(status, () => Task.FromResult<string?>(null)));
        var missing = await HyperVEnvironmentInspector.CheckEnableSupportAsync(status, () => Task.FromResult<string?>("Feature absent"));
        Assert.AreEqual(ApiErrorKind.Unsupported, missing.FirstIssue!.Failure!.Kind);
        Assert.AreEqual(status.FirstIssue.DiagnosticKind, missing.FirstIssue.DiagnosticKind);
        Assert.AreEqual(status.IsInstalled, missing.IsInstalled);
        Assert.AreEqual("Feature absent", missing.StatusText);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow(true)]
    public async Task UnknownOrReadyDoesNotProbeOptionalFeatures(bool? present)
    {
        var backend = new DiagnosticsBackend { Hypervisor = () => Task.FromResult(present) };
        var status = await HyperVEnvironmentInspector.GetAsync(backend, TimeSpan.FromSeconds(1));
        int probes = 0;
        await HyperVEnvironmentInspector.CheckEnableSupportAsync(status, () => { probes++; return Task.FromResult<string?>(null); });
        Assert.AreEqual(0, probes);
    }

    [TestMethod]
    [DataRow(false, HyperVCheckState.NotReady)]
    [DataRow(null, HyperVCheckState.Unknown)]
    public async Task FirstIssueStopsLaterQueries(bool? active, HyperVCheckState expected)
    {
        var backend = new DiagnosticsBackend { Hypervisor = () => Task.FromResult(active) };
        var result = await HyperVEnvironmentInspector.GetAsync(backend, TimeSpan.FromSeconds(1));
        Assert.AreEqual(expected, result.Hypervisor.State);
        Assert.AreEqual(HyperVCheckState.NotChecked, result.Vmms.State);
        Assert.AreEqual(HyperVCheckState.NotChecked, result.Wmi.State);
        Assert.AreEqual(0, backend.ServiceReads);
        Assert.AreEqual(0, backend.WmiReads);
        Assert.IsNull(result.IsInstalled);
        Assert.AreSame(result.Hypervisor, result.FirstIssue);
    }

    [TestMethod]
    public async Task DeniedServiceQueryPreservesUnknownAndOriginalError()
    {
        var backend = new DiagnosticsBackend { Service = () => Task.FromException<VmmsServiceInfo?>(new UnauthorizedAccessException("denied")) };
        var result = await HyperVEnvironmentInspector.GetAsync(backend, TimeSpan.FromSeconds(1));
        Assert.AreEqual(HyperVCheckState.Unknown, result.Vmms.State);
        Assert.AreEqual(HyperVDiagnosticKind.AccessDenied, result.Vmms.DiagnosticKind);
        Assert.AreEqual(ApiErrorKind.AccessDenied, result.Vmms.Failure!.Kind);
        Assert.IsNull(result.IsInstalled);
        Assert.AreEqual(0, backend.WmiReads);
    }

    [TestMethod]
    public async Task DiagnosticTimeoutLeavesUnderlyingReadAlive()
    {
        var pending = new TaskCompletionSource<bool?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new DiagnosticsBackend { Hypervisor = () => pending.Task };
        try
        {
            var result = await HyperVEnvironmentInspector.GetAsync(backend, TimeSpan.FromMilliseconds(20));
            Assert.AreEqual(HyperVDiagnosticKind.Timeout, result.Hypervisor.DiagnosticKind);
            Assert.IsFalse(pending.Task.IsCompleted);
            Assert.AreEqual(0, backend.ServiceReads);
        }
        finally { pending.TrySetResult(true); }
    }

    [TestMethod]
    public async Task SharedReadReusesOnlyPendingWork()
    {
        var flight = new HyperVEnvironmentInspector.SingleFlight<bool>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = flight.Run(() => { entered.SetResult(); return pending.Task; });
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreSame(first, flight.Run(() => throw new AssertFailedException("同一在途读取被重复提交")));
        }
        finally { pending.TrySetResult(true); }
        Assert.IsTrue(await first);
        Assert.IsFalse(await flight.Run(() => Task.FromResult(false)));
    }

    [TestMethod]
    public async Task FeatureFailureKeepsRestartRequirementAndPreventsBootWrite()
    {
        var backend = new ConfigurationBackend
        {
            Features = ApiResponse.Fail("component failure", kind: ApiErrorKind.OperationFailed)
                .WithRestartReason(RestartReason.PackageRegistration)
        };
        var result = await HyperVHostService.SetHyperVEnabledAsync(true, backend);
        Assert.IsFalse(result.Success);
        Assert.IsTrue(result.RequiresRestart);
        Assert.AreEqual(0, backend.BootReads);
        Assert.AreEqual(0, backend.BootWrites);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task EnablingRecoversStoppedVmmsAndVerifiesReadiness(bool recoverySucceeds)
    {
        var backend = new ConfigurationBackend();
        var service = new VmmsServiceInfo("Stopped", "Auto", 0, 0, 0, null, new(VmmsImageState.Exists, null));
        backend.Diagnostics.Service = () => Task.FromResult<VmmsServiceInfo?>(service);
        int attempts = 0;
        backend.Recover = () =>
        {
            attempts++;
            if (recoverySucceeds) service = service with { State = "Running" };
            return new(true, recoverySucceeds, recoverySucceeds ? null : "Start failed");
        };

        var result = await HyperVHostService.SetHyperVEnabledAsync(true, backend);

        Assert.AreEqual(1, attempts);
        Assert.AreEqual(recoverySucceeds, result.Success);
        Assert.IsFalse(result.RequiresRestart);
        Assert.AreEqual(recoverySucceeds ? 2 : 1, backend.DiagnosticsCalls);
        Assert.AreEqual(recoverySucceeds ? 1 : 0, backend.Diagnostics.WmiReads);
        var step = result.Steps.Single(step => step.Name == "RecoverVmms");
        Assert.AreEqual(recoverySucceeds ? OperationStepState.Succeeded : OperationStepState.Failed, step.State);
        Assert.AreEqual(recoverySucceeds ? null : "Start failed", step.Failure?.Message);
    }

    [TestMethod]
    public async Task DisablingChangesBootConfigurationAndRetainsInstalledFeatures()
    {
        var backend = new ConfigurationBackend { Launch = 1, Active = true };
        var result = await HyperVHostService.SetHyperVEnabledAsync(false, backend);
        Assert.IsTrue(result.Success);
        Assert.IsTrue(result.RequiresRestart);
        Assert.AreEqual(0, backend.FeatureCalls);
        Assert.AreEqual(1, backend.BootWrites);
        Assert.AreEqual(false, backend.LastWrite);
        Assert.AreEqual(0, backend.DiagnosticsCalls);
    }

    [TestMethod]
    public async Task AlreadyDisabledBootStillRequiresRestartWhileHypervisorRuns()
    {
        var backend = new ConfigurationBackend { Launch = 0, Active = true };
        var result = await HyperVHostService.SetHyperVEnabledAsync(false, backend);
        Assert.IsTrue(result.Success);
        Assert.IsTrue(result.RequiresRestart);
        Assert.AreEqual(0, backend.BootWrites);
        Assert.AreEqual(0, backend.FeatureCalls);
    }

    [TestMethod]
    public async Task UnknownFastProbeUsesDiagnosticsBeforeDecidingRestart()
    {
        var backend = new ConfigurationBackend { Launch = 0, Active = null };
        var result = await HyperVHostService.SetHyperVEnabledAsync(false, backend);
        Assert.IsTrue(result.Success);
        Assert.IsTrue(result.RequiresRestart);
        Assert.AreEqual(1, backend.DiagnosticsCalls);
        Assert.AreEqual(0, backend.BootWrites);
    }

    [TestMethod]
    public async Task UnrecognizedBootValueIsKeptIntact()
    {
        var backend = new ConfigurationBackend { Launch = 99 };
        var result = await HyperVHostService.SetHyperVEnabledAsync(false, backend);
        Assert.AreEqual(ApiErrorKind.InvalidState, result.ErrorKind);
        Assert.AreEqual(0, backend.BootWrites);
        Assert.IsFalse(result.RequiresRestart);
    }

    [TestMethod]
    public void FeatureInstallerResolveEdition_UsesEditionIdOverSpoofedProductType()
    {
        Assert.AreEqual((false, false), HyperVFeatureInstaller.ResolveEdition("ServerNT", "ProfessionalWorkstation"));
        Assert.AreEqual((false, false), HyperVFeatureInstaller.ResolveEdition("ServerNT", "ServerRdsh"));
        Assert.AreEqual((false, true), HyperVFeatureInstaller.ResolveEdition("ServerNT", "Core"));
        Assert.AreEqual((false, true), HyperVFeatureInstaller.ResolveEdition("WinNT", "CoreSingleLanguage"));
        Assert.AreEqual((true, false), HyperVFeatureInstaller.ResolveEdition("ServerNT", "ServerDatacenter"));
        Assert.AreEqual((true, false), HyperVFeatureInstaller.ResolveEdition("LanmanNT", "ServerStandard"));
        Assert.AreEqual((true, false), HyperVFeatureInstaller.ResolveEdition("ServerNT", ""));
        Assert.ThrowsExactly<InvalidOperationException>(() => HyperVFeatureInstaller.ResolveEdition("Unknown", "Professional"));
    }

    private sealed class DiagnosticsBackend : HyperVEnvironmentInspector.IBackend
    {
        internal Func<Task<bool?>> Hypervisor = () => Task.FromResult<bool?>(true);
        internal Func<Task<VmmsServiceInfo?>> Service = () => Task.FromResult<VmmsServiceInfo?>(
            new("Running", "Auto", 0, 0, 42, null, new(VmmsImageState.NotChecked, null)));
        internal int ServiceReads, WmiReads;
        public Task<bool?> ReadHypervisorAsync() => Hypervisor();
        public Task<VmmsServiceInfo?> ReadVmmsAsync() { ServiceReads++; return Service(); }
        public Task<bool> ReadWmiAsync() { WmiReads++; return Task.FromResult(true); }
    }

    private sealed class ConfigurationBackend : HyperVHostService.IConfigurationBackend
    {
        internal ApiResponse Features = ApiResponse.Ok();
        internal ulong Launch = 1;
        internal bool? Active = true, LastWrite;
        internal int FeatureCalls, BootReads, BootWrites, DiagnosticsCalls;
        internal readonly DiagnosticsBackend Diagnostics = new();
        internal Func<VmmsRecoveryResult> Recover = () => throw new AssertFailedException("Unexpected VMMS recovery");
        public Task<VmmsRecoveryResult> StartVmmsIfStoppedAsync() => Task.FromResult(Recover());
        public Task<ApiResponse> EnableFeaturesAsync() { FeatureCalls++; return Task.FromResult(Features); }
        public ApiResponse<ulong> ReadLaunchType() { BootReads++; return ApiResponse<ulong>.Ok(Launch); }
        public Task<ApiResponse> WriteLaunchTypeAsync(bool enabled) { BootWrites++; LastWrite = enabled; return Task.FromResult(ApiResponse.Ok()); }
        public Task<bool?> ReadHypervisorStateAsync() => Task.FromResult(Active);
        public Task<HyperVEnvironmentStatus> GetDiagnosticsAsync()
        {
            DiagnosticsCalls++;
            return HyperVEnvironmentInspector.GetAsync(Diagnostics, TimeSpan.FromSeconds(1));
        }
    }
}
