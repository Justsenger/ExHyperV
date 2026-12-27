using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
[TestCategory("OperationQuery")]
public sealed class WmiCompatibilityTests
{
    [TestMethod]
    public void PerfControlLegacyPresenceUsesDetailOnlyWhenSchedulerQueryIsUnavailable()
    {
        static HypervisorDetail? Forbidden() => throw new AssertFailedException();
        foreach (var role in Enum.GetValues<HypervisorPartitionRole>())
        {
            bool present = VmPerfControlSupportInfo.ResolvePresence(19045, false, false,
                () => new(role, 0, 0, System.Runtime.InteropServices.Architecture.X64));
            Assert.AreEqual(role != HypervisorPartitionRole.NoHypervisor, present);
        }
        Assert.IsFalse(VmPerfControlSupportInfo.ResolvePresence(19041, false, false, () => null));
        Assert.IsFalse(VmPerfControlSupportInfo.ResolvePresence(19045, true, false, Forbidden));
        Assert.IsTrue(VmPerfControlSupportInfo.ResolvePresence(20348, true, true, Forbidden));
        Assert.IsFalse(VmPerfControlSupportInfo.ResolvePresence(20348, false, false, Forbidden));
        Assert.IsTrue(new VmPerfControlSupportInfo(20348, true, 1, null).SupportsCap);
        Assert.IsFalse(new VmPerfControlSupportInfo(20348, true, 1, false).SupportsCap);
        Assert.IsFalse(new VmPerfControlSupportInfo(19045, true, 0, null).SupportsCap);
    }

    private static readonly VmProcessorService.HostCapabilities Host = new(true, false, true);

    [TestMethod]
    [DataRow(19041, "9.0", false, false, 2, "HugePagesEnabled")]
    [DataRow(26100, "8.2", true, false, 0, "BackingPageSize")]
    [DataRow(29531, "9.0", true, false, 2, "BackingPageSize")]
    [DataRow(29531, "11.2", true, true, 1, "HugePagesEnabled")]
    [DataRow(29683, "12.4", true, false, 2, "HugePagesEnabled")]
    [DataRow(29683, "12.5", true, true, 0, "BackingPageSize")]
    public void PageSize_UsesOnlySupportedEncoding(int hostBuild, string version, bool direct, bool mapping, int size, string column)
    {
        using var scope = VmFeatureDiagnostics.PushHostBuildOverride(hostBuild);
        var raw = new Dictionary<string, object?>
        {
            ["VirtualQuantity"] = 2048UL, ["Reservation"] = 2048UL, ["Limit"] = 2048UL,
            ["HugePagesEnabled"] = size != 2
        };
        byte original = size == 1 ? (byte)2 : (byte)1;
        if (direct) raw["BackingPageSize"] = original;
        if (mapping) raw["MappingPageSize"] = original;
        var current = new VmMemorySettings { Startup = 2048, SupportedProps = [.. raw.Keys], BackingPageSize = original };
        var target = current.Clone();
        target.BackingPageSize = (byte)size;
        var selection = SettingsSelection<VmMemorySettings>.Capture(target, [nameof(target.BackingPageSize)]);
        var validation = VmMemoryService.ValidateMemoryChange(current, target, VmState.PoweredOff, vmVersion: version);
        Assert.IsTrue(validation.Success, validation.Error);
        var writes = VmMemoryService.BuildMemoryWrites(raw, target, selection, false, version);
        Assert.AreEqual<object>(column == "HugePagesEnabled" ? size == 2 : (byte)size, writes[column]);
        Assert.IsFalse(writes.ContainsKey(column == "HugePagesEnabled" ? "BackingPageSize" : "HugePagesEnabled"));
        Assert.AreEqual(mapping && column == "BackingPageSize", writes.ContainsKey("MappingPageSize"));
        if (writes.TryGetValue("MappingPageSize", out var mapped)) Assert.AreEqual((byte)size, mapped);
    }

    [TestMethod]
    public void PageSize_ReportsMissingLegacyAndChecksValueSpecificThresholds()
    {
        using var scope = VmFeatureDiagnostics.PushHostBuildOverride(29683);
        var current = new VmMemorySettings { Startup = 2048, SupportedProps = ["BackingPageSize", "HugePagesEnabled"], BackingPageSize = 1 };
        var request = current.Clone();
        request.BackingPageSize = 0;
        VmModificationCondition Condition(string version) => VmMemoryService.GetModificationCondition(
            current, nameof(current.BackingPageSize), VmState.PoweredOff, version);
        Assert.IsTrue(Condition("12.4").CanModify);
        var result = VmMemoryService.ValidateMemoryChange(current, request, VmState.PoweredOff, vmVersion: "12.4");
        Assert.AreEqual(ApiErrorKind.Unsupported, result.ErrorKind);
        StringAssert.Contains(result.Error, "12.5");
        current.SupportedProps.Remove("HugePagesEnabled");
        Assert.IsFalse(Condition("12.4").CanModify);
        Assert.IsTrue(Condition("12.5").CanModify);
        current.SupportedProps.Clear();
        Assert.AreEqual(ConditionReasonCode.HostSettingMissing, Condition("12.5").ReasonCode);
        current.SupportedProps.Add("HugePagesEnabled");
        Assert.IsFalse(VmMemoryService.ValidateMemoryChange(current, request, VmState.PoweredOff, vmVersion: "12.5").Success);
        using var earlier = VmFeatureDiagnostics.PushHostBuildOverride(26100);
        current.SupportedProps.Add("BackingPageSize");
        request.BackingPageSize = 2;
        Assert.IsFalse(VmMemoryService.ValidateMemoryChange(current, request, VmState.PoweredOff, vmVersion: "8.2").Success);
        Assert.IsTrue(VmMemoryService.ValidateMemoryChange(current, request, VmState.PoweredOff, vmVersion: "8.3").Success);
    }

    [TestMethod]
    [DataRow("BackingType")]
    [DataRow("BackingPageSize")]
    public void PhysicalBacking_AlsoClearsPinning(string field)
    {
        var current = new VmMemorySettings { Startup = 2048, BackingType = 1, BackingPageSize = 1, EnableGpaPinning = true };
        var request = new VmMemorySettings { BackingType = 0, BackingPageSize = 2 };
        var selection = SettingsSelection<VmMemorySettings>.Capture(request, [field]);
        var target = VmMemoryService.MergeMemorySelection(current, selection);
        Assert.AreEqual(false, target.EnableGpaPinning);
        var writes = VmMemoryService.BuildMemoryWrites(new Dictionary<string, object?>
        {
            ["EnableGpaPinning"] = true, ["BackingType"] = (byte)1, ["BackingPageSize"] = (byte)1,
            ["VirtualQuantity"] = 2048UL, ["Reservation"] = 2048UL, ["Limit"] = 2048UL
        }, target, selection, false, "12.5");
        Assert.AreEqual(false, writes["EnableGpaPinning"]);
    }

    [TestMethod]
    [DataRow(26100, true, 1, null, true, false)]
    [DataRow(26100, true, 4, true, false, false)]
    [DataRow(28000, true, 4, true, true, false)]
    [DataRow(28000, true, 2, true, true, false)]
    [DataRow(28000, true, 3, false, false, false)]
    [DataRow(28000, true, 3, null, true, true)]
    [DataRow(29531, true, 1, true, true, true)]
    [DataRow(29531, false, 1, true, false, false)]
    public void Frequency_ConditionMatchesSubmit(int build, bool present, int scheduler, bool? kernel, bool cap, bool hints)
    {
        var host = Host with { PerfControl = new(build, present, (byte)scheduler, kernel) };
        foreach (var name in new[] { "PerfCpuFreqCapMhz", "PerfCpuFreqMinMhz", "PerfCpuFreqDesiredMhz",
            "PerfCpuEnergyPerformancePreference", "PerfCpuAutonomousActivityWindow", "PerfCpuIgnoreHostMaxFrequency" })
        {
            var before = new VmProcessorSettings { SupportedProps = [name] };
            var after = before.Clone();
            typeof(VmProcessorSettings).GetProperty(name)!.SetValue(after, name == "PerfCpuIgnoreHostMaxFrequency" ? true : 10u);
            bool expected = name == "PerfCpuFreqCapMhz" ? cap : hints;
            var condition = VmProcessorService.GetModificationCondition(before, name, VmState.PoweredOff, host, "9.0");
            var submit = VmProcessorService.ValidateProcessorChange(before, after, VmState.PoweredOff, host, "9.0");
            Assert.AreEqual(expected, condition.CanModify, name);
            Assert.AreEqual(expected, submit.Success, name);
            if (!expected) Assert.AreEqual(ApiErrorKind.Unsupported, submit.ErrorKind);
        }
    }

    [TestMethod]
    public void Frequency_UnknownProbeAndExplicitAutonomousMode()
    {
        Assert.IsNull(VmPerfControlSupportInfo.DecodeSelectionSupport(-1, 0));
        Assert.AreEqual(false, VmPerfControlSupportInfo.DecodeSelectionSupport(0, 0));
        Assert.AreEqual(true, VmPerfControlSupportInfo.DecodeSelectionSupport(0, 1));
        Assert.IsFalse(VmPowerService.ShouldRefreshCppc(_ => true, _ => uint.MaxValue, false));
        Assert.IsFalse(VmPowerService.ShouldRefreshCppc(_ => true, _ => null, false));
        Assert.IsFalse(VmPowerService.ShouldRefreshCppc(n => n != "PerfCpuFreqMinMhz", _ => 1, true));
        Assert.IsTrue(VmPowerService.ShouldRefreshCppc(_ => true, n => n == "PerfCpuFreqDesiredMhz" ? 0u : null, false));
        Assert.IsTrue(VmPowerService.ShouldRefreshCppc(_ => true, _ => null, true));
    }

    [TestMethod]
    public void Isolation_RequiresAdvertisedTypeAndBothTemplateColumns()
    {
        var support = new VmIsolationSupport(true, ["TDX", "Disabled"]);
        Assert.IsTrue(VmCreateService.SupportsIsolation(2, "TDX", support));
        Assert.IsFalse(VmCreateService.SupportsIsolation(2, "SNP", support));
        Assert.IsFalse(VmCreateService.SupportsIsolation(1, "TDX", support));
        Assert.IsFalse(VmCreateService.SupportsIsolation(2, "TDX", support with { Supported = false }));
        Assert.IsFalse(VmCreateService.HasIsolationColumns(n => n == "GuestStateIsolationEnabled"));
        Assert.IsFalse(VmCreateService.HasIsolationColumns(n => n == "GuestStateIsolationType"));
        Assert.IsTrue(VmCreateService.HasIsolationColumns(_ => true));
    }

    [TestMethod]
    [DataRow(false, "Memory")]
    [DataRow(true, "Memory")]
    [DataRow(false, "Processor")]
    [DataRow(true, "Processor")]
    public async Task PartialNumaFailure_PreservesSuccessfulFirstStep(bool write, string primary)
    {
        var steps = new List<OperationStepResult> { OperationStepResult.From(primary, ApiResponse.Ok()) };
        Task<ApiResponse<bool?>> Read(Guid _) => Task.FromResult(write ? ApiResponse<bool?>.Ok(false)
            : ApiResponse<bool?>.Fail("read", kind: ApiErrorKind.AccessDenied));
        Task<ApiResponse> Set(Guid _, bool on) => Task.FromResult(ApiResponse.Fail("set", kind: ApiErrorKind.AccessDenied));
        var result = primary == "Memory"
            ? await VmMemoryService.RestoreVirtualNumaAfterDisablingDynamicMemoryAsync(Guid.NewGuid(), true, false, false, steps, Read, Set)
            : await VmMemoryService.EnsureVirtualNumaAsync(Guid.NewGuid(), steps, Read, Set);
        Assert.IsFalse(result.Success);
        Assert.AreEqual(CoreErrorCode.PartialVnumaRestoreFailed, result.DiagnosticCode);
        Assert.AreEqual(ApiErrorKind.AccessDenied, result.ErrorKind);
        Assert.AreEqual(2, result.Steps.Count);
        Assert.AreEqual(primary, result.Steps[0].Name);
        Assert.AreEqual(OperationStepState.Succeeded, result.Steps[0].State);
        Assert.AreEqual(write ? "EnableVirtualNuma" : "ReadVirtualNuma", result.Steps[1].Name);
    }

    [TestMethod]
    [DataRow(3, 100, 100, true)]
    [DataRow(3, 2160, 5120, true)]
    [DataRow(3, 7680, 4321, true)]
    [DataRow(3, 4322, 4322, false)]
    [DataRow(3, 99, 200, false)]
    [DataRow(3, 100, 7681, false)]
    [DataRow(2, 0, 0, true)]
    [DataRow(4, 0, 0, true)]
    [DataRow(1, 800, 600, false)]
    public void FixedResolution_UsesBothOrientations(int type, int width, int height, bool allowed)
        => Assert.AreEqual(allowed, VmDisplaySettingsService.GetResolutionError(type, width, height) == null);

    [TestMethod]
    public void ApicAndClusterMode_ValidateChangesOnly()
    {
        var before = new VmProcessorSettings { ApicMode = VmApicMode.Default };
        var after = before.Clone();
        after.ApicMode = VmApicMode.X2Apic;
        Assert.AreEqual(1, VmConfigurationState.ParseGeneration("Microsoft:Hyper-V:SubType:1"));
        Assert.AreEqual(2, VmConfigurationState.ParseGeneration("Microsoft:Hyper-V:SubType:2"));
        Assert.IsFalse(VmProcessorService.ValidateProcessorChange(before, after, VmState.PoweredOff, Host, "10.0", 1).Success);
        Assert.IsTrue(VmProcessorService.ValidateProcessorChange(before, after, VmState.PoweredOff, Host, "10.0", 2).Success);
        var denied = Host with { DynamicClusterAllowed = false };
        after = before.Clone();
        after.CompatibilityForMigrationMode = VmMigrationCompatibilityMode.CommonClusterFeatureSet;
        Assert.IsFalse(VmProcessorService.ValidateProcessorChange(before, after, VmState.PoweredOff, denied, "10.0").Success);
        Assert.IsTrue(VmProcessorService.ValidateProcessorChange(before, after, VmState.PoweredOff, Host, "10.0").Success);
        before.CompatibilityForMigrationMode = VmMigrationCompatibilityMode.MinimumFeatureSet;
        Assert.IsTrue(VmProcessorService.ValidateProcessorChange(after, before, VmState.PoweredOff, denied, "9.0").Success);
    }

    [TestMethod]
    [DataRow("EnablePerfmonArchPmu", false, "9.3", "10.0")]
    [DataRow("PhysicalAddressWidth", false, "11.0", "11.1")]
    [DataRow("LpiMode", false, "12.0", "12.1")]
    [DataRow("DynMemOperationAlignment", true, "11.2", "12.0")]
    [DataRow("EnableGpaPinning", true, "12.4", "12.5")]
    public void VersionThresholds_MatchWriteBranches(string name, bool memory, string below, string minimum)
    {
        Assert.IsFalse(VmFeatureDiagnostics.EvaluateVmVersionRequirement(name, memory, below).CanModify);
        Assert.IsTrue(VmFeatureDiagnostics.EvaluateVmVersionRequirement(name, memory, minimum).CanModify);
    }

    [TestMethod]
    public void Mmio_MissingColumnPreventsSubmissionAndZeroIsExplicit()
    {
        var writes = new Dictionary<string, ulong>();
        const string name = "HighMmioGapBase";
        var failure = Assert.Throws<CoreOperationException>(() =>
            VmMmioService.WriteSetting(name, 0, _ => false, writes.Add));
        Assert.AreEqual(ApiErrorKind.Unsupported, failure.Result.ErrorKind);
        Assert.IsEmpty(writes);
        VmMmioService.WriteSetting(name, 0, n => n == name, writes.Add);
        Assert.AreEqual(0UL, writes[name]);
    }

    [TestMethod]
    [DataRow("LowSizeMiB")]
    [DataRow("HighSizeMiB")]
    [DataRow("HighBaseMiB")]
    public async Task Mmio_NullIsRejectedBeforeWmi(string property)
    {
        var result = await VmMmioService.SetSettingAsync(Guid.NewGuid(), new VmMmioSettings(), property);
        Assert.AreEqual(ApiErrorKind.InvalidArgument, result.ErrorKind);
    }
}
