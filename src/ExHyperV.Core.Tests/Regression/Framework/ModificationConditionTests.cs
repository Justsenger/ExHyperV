using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class ModificationConditionTests
{
    private static readonly VmProcessorService.HostCapabilities Intel = new(true, false, true);

    [TestMethod]
    public void LiveDynamicMaximumCannotDecreaseButMinimumCan()
    {
        var current = new VmMemorySettings { Startup = 1024, Minimum = 512, Maximum = 4096, Buffer = 20, Weight = 5000, DynamicMemoryEnabled = true };
        var requested = current.Clone();
        requested.Maximum = 3072;
        Assert.IsFalse(VmMemoryService.ValidateMemoryChange(current, requested, VmState.Running).Success);
        Assert.IsFalse(VmMemoryService.ValidateMemoryChange(current, requested, VmState.Running, nameof(current.Maximum)).Success);
        Assert.IsTrue(VmMemoryService.ValidateMemoryChange(current, requested, VmState.PoweredOff).Success);
        requested.Maximum = 8192;
        Assert.IsTrue(VmMemoryService.ValidateMemoryChange(current, requested, VmState.Running).Success);
        requested.Maximum = current.Maximum;
        requested.Minimum = 256;
        Assert.IsTrue(VmMemoryService.ValidateMemoryChange(current, requested, VmState.Running).Success);
    }

    [TestMethod]
    public void OfflineProcessorConditionMatchesSubmissionForEveryPowerState()
    {
        var current = new VmProcessorSettings { Count = 4, SupportedProps = ["VirtualQuantity"] };
        var requested = current.Clone();
        requested.Count = 8;
        foreach (var state in Enum.GetValues<VmState>())
        {
            var condition = VmProcessorService.GetModificationCondition(current, nameof(current.Count), state, Intel);
            var result = VmProcessorService.ValidateProcessorChange(current, requested, state, Intel);
            Assert.AreEqual(state == VmState.PoweredOff, condition.CanModify, state.ToString());
            Assert.AreEqual(condition.CanModify, result.Success);
            Assert.AreEqual(condition.ErrorKind, result.ErrorKind);
            Assert.AreEqual(condition.Reason, result.Error);
            Assert.AreEqual(state == VmState.PoweredOff ? null : (VmState?)VmState.PoweredOff, condition.RequiredState);
        }
    }

    [TestMethod]
    public void PerfmonToggleConditionsMatchWholeRequestValidation()
    {
        foreach (bool pmu in new[] { false, true })
        foreach (bool pebs in new[] { false, true })
        foreach (bool ipt in new[] { false, true })
        foreach (string name in new[] { nameof(VmProcessorSettings.EnablePerfmonPmu), nameof(VmProcessorSettings.EnablePerfmonPebs), nameof(VmProcessorSettings.EnablePerfmonIpt) })
        {
            var current = new VmProcessorSettings { EnablePerfmonPmu = pmu, EnablePerfmonPebs = pebs, EnablePerfmonIpt = ipt,
                SupportedProps = ["EnablePerfmonPmu", "EnablePerfmonPebs", "EnablePerfmonIpt"] };
            var requested = current.Clone();
            var property = typeof(VmProcessorSettings).GetProperty(name)!;
            property.SetValue(requested, !(bool)property.GetValue(current)!);
            var condition = VmProcessorService.GetModificationCondition(current, name, VmState.PoweredOff, Intel);
            var result = VmProcessorService.ValidateProcessorChange(current, requested, VmState.PoweredOff, Intel);
            Assert.AreEqual(condition.CanModify, result.Success, $"{pmu}/{pebs}/{ipt}: {name}");
            Assert.AreEqual(condition.Reason, result.Error);
        }
    }

    [TestMethod]
    public void RuntimeAndUnsupportedProcessorSettingsAreDistinct()
    {
        var settings = new VmProcessorSettings
        {
            SupportedProps = ["Limit", "Reservation", "Weight", "EnableHostResourceProtection", "PerfCpuFreqMinMhz", "PerfCpuFreqCapMhz", "LpiMode"]
        };
        var allStates = Enum.GetValues<VmState>();
        Assert.AreEqual(23, allStates.Length);

        foreach (var state in allStates)
        {
            bool expectedRuntime = state is VmState.PoweredOff or VmState.Running;
            foreach (string runtimeProp in new[]
            {
                nameof(settings.Limit),
                nameof(settings.Reservation),
                nameof(settings.RelativeWeight),
                nameof(settings.EnableHostResourceProtection),
                nameof(settings.PerfCpuFreqMinMhz)
            })
            {
                var current = new VmProcessorSettings
                {
                    Limit = 100000,
                    Reservation = 0,
                    RelativeWeight = 100,
                    EnableHostResourceProtection = false,
                    PerfCpuFreqMinMhz = 1000,
                    SupportedProps = new HashSet<string>(settings.SupportedProps, StringComparer.OrdinalIgnoreCase)
                };
                var requested = current.Clone();
                switch (runtimeProp)
                {
                    case nameof(settings.Limit): requested.Limit = 50000; break;
                    case nameof(settings.Reservation): requested.Reservation = 10000; break;
                    case nameof(settings.RelativeWeight): requested.RelativeWeight = 200; break;
                    case nameof(settings.EnableHostResourceProtection): requested.EnableHostResourceProtection = true; break;
                    default: requested.PerfCpuFreqMinMhz = 1500; break;
                }
                var cond = VmProcessorService.GetModificationCondition(current, runtimeProp, state, Intel, "12.3");
                var val = VmProcessorService.ValidateProcessorChange(current, requested, state, Intel, "12.3");
                Assert.AreEqual(expectedRuntime, cond.CanModify, $"{runtimeProp}/{state}");
                Assert.AreEqual(cond.CanModify, val.Success, $"{runtimeProp}/{state}");
                Assert.AreEqual(cond.ErrorKind, val.ErrorKind, $"{runtimeProp}/{state}");
                Assert.AreEqual(cond.Reason, val.Error, $"{runtimeProp}/{state}");
            }
        }

        // VM configuration version requirement matches between GetModificationCondition and ValidateProcessorChange.
        var capCurrent = new VmProcessorSettings { PerfCpuFreqCapMhz = null, SupportedProps = ["PerfCpuFreqCapMhz"] };
        var capRequested = capCurrent.Clone();
        capRequested.PerfCpuFreqCapMhz = 2400;
        var capCond = VmProcessorService.GetModificationCondition(capCurrent, nameof(capCurrent.PerfCpuFreqCapMhz), VmState.PoweredOff, Intel, "9.0");
        var capVal = VmProcessorService.ValidateProcessorChange(capCurrent, capRequested, VmState.PoweredOff, Intel, "9.0");
        Assert.IsFalse(capCond.CanModify);
        Assert.AreEqual(ApiErrorKind.Unsupported, capCond.ErrorKind);
        Assert.AreEqual(ConditionReasonCode.VmConfigVersionTooLow, capCond.ReasonCode);
        Assert.AreEqual(capCond.CanModify, capVal.Success);
        Assert.AreEqual(capCond.ErrorKind, capVal.ErrorKind);
        Assert.AreEqual(capCond.Reason, capVal.Error);

        Assert.AreEqual(ApiErrorKind.Unsupported,
            VmProcessorService.GetModificationCondition(settings, nameof(settings.LpiMode), VmState.PoweredOff, Intel).ErrorKind);
        Assert.AreEqual(ApiErrorKind.Unsupported,
            VmProcessorService.GetModificationCondition(settings, nameof(settings.Count), VmState.PoweredOff, Intel).ErrorKind);
        int originalCount = settings.SupportedProps.Count;
        var clone = settings.Clone();
        clone.SupportedProps.Clear();
        Assert.AreEqual(originalCount, settings.SupportedProps.Count);
    }

    [TestMethod]
    public void MemoryConditionsMatchWritesForStaticAndDynamicMemory()
    {
        var amd = new VmProcessorService.HostCapabilities(false, false, false);
        var allStates = Enum.GetValues<VmState>();
        Assert.AreEqual(23, allStates.Length);

        foreach (int generation in new[] { 1, 2 })
        foreach (bool dynamic in new[] { false, true })
        foreach (var state in allStates)
        foreach (string name in new[]
        {
            nameof(VmMemorySettings.Startup),
            nameof(VmMemorySettings.Minimum),
            nameof(VmMemorySettings.Maximum),
            nameof(VmMemorySettings.Buffer),
            nameof(VmMemorySettings.Weight),
            nameof(VmMemorySettings.DynamicMemoryEnabled)
        })
        {
            var current = new VmMemorySettings { Startup = 1024, Minimum = 512, Maximum = 4096, Buffer = 20, Weight = 5000, DynamicMemoryEnabled = dynamic };
            var requested = current.Clone();
            switch (name)
            {
                case nameof(current.Startup): requested.Startup = 2048; break;
                case nameof(current.Minimum): requested.Minimum = 768; break;
                case nameof(current.Maximum): requested.Maximum = 8192; break;
                case nameof(current.Buffer): requested.Buffer = 25; break;
                case nameof(current.Weight): requested.Weight = 6000; break;
                default: requested.DynamicMemoryEnabled = !dynamic; break;
            }
            var condition = VmMemoryService.GetModificationCondition(current, name, state, vmVersion: "12.0", generation: generation, isIntelHost: true);
            var result = VmMemoryService.ValidateMemoryChange(current, requested, state, name, host: Intel, vmVersion: "12.0", generation: generation);
            bool expected = state == VmState.PoweredOff || (state == VmState.Running && name switch
            {
                nameof(VmMemorySettings.Weight) => true,
                nameof(VmMemorySettings.Startup) => !dynamic && generation == 2,
                nameof(VmMemorySettings.Minimum) or nameof(VmMemorySettings.Maximum) or nameof(VmMemorySettings.Buffer) => dynamic,
                _ => false
            });
            Assert.AreEqual(expected, condition.CanModify, $"gen{generation}/{dynamic}/{state}/{name}");
            Assert.AreEqual(condition.CanModify, result.Success, $"gen{generation}/{dynamic}/{state}/{name}");
            Assert.AreEqual(condition.ErrorKind, result.ErrorKind, $"gen{generation}/{dynamic}/{state}/{name}");
            Assert.AreEqual(condition.Reason, result.Error, $"gen{generation}/{dynamic}/{state}/{name}");
        }

        // AMD x64 blocks enabling SGX in both GetModificationCondition and ValidateMemoryChange.
        var sgxOff = new VmMemorySettings { Startup = 1024, SgxEnabled = false, SgxSize = 64, SupportedProps = ["SgxEnabled", "SgxSize"] };
        var sgxOnReq = sgxOff.Clone();
        sgxOnReq.SgxEnabled = true;
        var amdCond = VmMemoryService.GetModificationCondition(sgxOff, nameof(sgxOff.SgxEnabled), VmState.PoweredOff, "12.0", 2, isIntelHost: false);
        var amdVal = VmMemoryService.ValidateMemoryChange(sgxOff, sgxOnReq, VmState.PoweredOff, nameof(sgxOff.SgxEnabled), host: amd, vmVersion: "12.0");
        Assert.IsFalse(amdCond.CanModify);
        Assert.AreEqual(ConditionReasonCode.RequiresIntel, amdCond.ReasonCode);
        Assert.AreEqual(ApiErrorKind.Unsupported, amdCond.ErrorKind);
        Assert.AreEqual(amdCond.CanModify, amdVal.Success);
        Assert.AreEqual(amdCond.ErrorKind, amdVal.ErrorKind);

        var intelCond = VmMemoryService.GetModificationCondition(sgxOff, nameof(sgxOff.SgxEnabled), VmState.PoweredOff, "12.0", 2, isIntelHost: true);
        var intelVal = VmMemoryService.ValidateMemoryChange(sgxOff, sgxOnReq, VmState.PoweredOff, nameof(sgxOff.SgxEnabled), host: Intel, vmVersion: "12.0");
        Assert.IsTrue(intelCond.CanModify);
        Assert.IsTrue(intelVal.Success);

        // Turning off already-enabled SGX on AMD is allowed when powered off and blocked otherwise.
        var sgxEnabled = new VmMemorySettings { Startup = 1024, SgxEnabled = true, SupportedProps = ["SgxEnabled"] };
        var sgxOffReq = sgxEnabled.Clone();
        sgxOffReq.SgxEnabled = false;
        foreach (var state in allStates)
        {
            var c = VmMemoryService.GetModificationCondition(sgxEnabled, nameof(sgxEnabled.SgxEnabled), state, "12.0", 2, isIntelHost: false);
            var v = VmMemoryService.ValidateMemoryChange(sgxEnabled, sgxOffReq, state, nameof(sgxEnabled.SgxEnabled), host: amd, vmVersion: "12.0");
            Assert.AreEqual(state == VmState.PoweredOff, c.CanModify, state.ToString());
            Assert.AreEqual(c.CanModify, v.Success, state.ToString());
        }

        // VM configuration version check matches between GetModificationCondition and ValidateMemoryChange.
        var cxlCurrent = new VmMemorySettings { Startup = 1024, CxlEnabled = false, SupportedProps = ["CxlEnabled"] };
        var cxlRequested = cxlCurrent.Clone();
        cxlRequested.CxlEnabled = true;
        var verCond = VmMemoryService.GetModificationCondition(cxlCurrent, nameof(cxlCurrent.CxlEnabled), VmState.PoweredOff, "12.0", 2, isIntelHost: true);
        var verVal = VmMemoryService.ValidateMemoryChange(cxlCurrent, cxlRequested, VmState.PoweredOff, nameof(cxlCurrent.CxlEnabled), host: Intel, vmVersion: "12.0");
        Assert.IsFalse(verCond.CanModify);
        Assert.AreEqual(ConditionReasonCode.VmConfigVersionTooLow, verCond.ReasonCode);
        Assert.AreEqual(ApiErrorKind.Unsupported, verCond.ErrorKind);
        Assert.AreEqual(verCond.CanModify, verVal.Success);
        Assert.AreEqual(verCond.ErrorKind, verVal.ErrorKind);
        Assert.AreEqual(verCond.Reason, verVal.Error);

        // Default 3-arg overload remains consistent with default ValidateMemoryChange.
        foreach (var state in allStates)
        {
            var current = new VmMemorySettings { Startup = 1024, Weight = 5000 };
            var requested = current.Clone();
            requested.Startup = 2048;
            var cond3 = VmMemoryService.GetModificationCondition(current, nameof(current.Startup), state);
            var val3 = VmMemoryService.ValidateMemoryChange(current, requested, state, nameof(current.Startup));
            Assert.AreEqual(cond3.CanModify, val3.Success, state.ToString());
            Assert.AreEqual(cond3.ErrorKind, val3.ErrorKind, state.ToString());
        }

        var missing = new VmMemorySettings { SupportedProps = ["VirtualQuantity"] };
        Assert.AreEqual(ApiErrorKind.Unsupported, VmMemoryService.GetModificationCondition(missing, nameof(missing.CxlEnabled), VmState.PoweredOff).ErrorKind);
        var clone = missing.Clone();
        clone.SupportedProps!.Clear();
        Assert.AreEqual(1, missing.SupportedProps.Count);
    }

    [TestMethod]
    public void PcieAndCompactionStayDisabledBeforeSubmission()
    {
        var pcie = new VmPcieSettings { SystemSettingsAvailable = true, BootPciExpressAvailable = true };
        var device = new VmPcieDeviceSetting { GuestModeAvailable = true };
        var disk = new VmStorageAttachment { DriveType = "HardDisk", DiskType = "Virtual", ControllerType = "IDE", PathOrDiskNumber = @"D:\VM\disk.vhdx" };
        var fixedDisk = new VmStorageAttachment { DriveType = "HardDisk", DiskType = "Virtual", VhdType = "Fixed", ControllerType = "SCSI", PathOrDiskNumber = @"D:\VM\fixed.vhdx" };
        foreach (var state in Enum.GetValues<VmState>())
        {
            var conditions = new[] {
                VmPcieService.GetModificationCondition(pcie, nameof(pcie.Topology), state),
                VmPcieService.GetDeviceModeModificationCondition(device, state),
                VmStorageService.GetCompactionCondition(disk, state),
                VmStorageService.GetRemovalCondition(disk, state),
                VmStorageService.GetMediaModificationCondition(disk, state) };
            foreach (var condition in conditions)
            {
                Assert.AreEqual(state == VmState.PoweredOff, condition.CanModify);
                if (!condition.CanModify) Assert.AreEqual(VmState.PoweredOff, condition.RequiredState);
            }
            var gen1Pcie = VmPcieService.GetModificationCondition(pcie, nameof(pcie.Topology), state, generation: 1);
            Assert.IsFalse(gen1Pcie.CanModify);
            Assert.AreEqual(ApiErrorKind.Unsupported, gen1Pcie.ErrorKind);
            Assert.AreEqual(ConditionReasonCode.RequiresGeneration2, gen1Pcie.ReasonCode);

            var gen1Dev = VmPcieService.GetDeviceModeModificationCondition(device, state, generation: 1);
            Assert.IsFalse(gen1Dev.CanModify);
            Assert.AreEqual(ApiErrorKind.Unsupported, gen1Dev.ErrorKind);
            Assert.AreEqual(ConditionReasonCode.RequiresGeneration2, gen1Dev.ReasonCode);

            var fixedCond = VmStorageService.GetCompactionCondition(fixedDisk, state);
            Assert.IsFalse(fixedCond.CanModify);
            Assert.AreEqual(ApiErrorKind.Unsupported, fixedCond.ErrorKind);
        }
        Assert.AreEqual(ApiErrorKind.InvalidArgument, VmPcieService.GetModificationCondition(pcie, "UnknownProp", VmState.PoweredOff, generation: 1).ErrorKind);
        Assert.AreEqual(ApiErrorKind.Unsupported, VmPcieService.GetModificationCondition(new(), nameof(pcie.Topology), VmState.PoweredOff).ErrorKind);
        Assert.AreEqual(ApiErrorKind.Unsupported, VmStorageService.GetCompactionCondition(new(), VmState.PoweredOff).ErrorKind);

        // PrepareAddSource(..., createIsoDirectory: false) performs no directory creation side effect.
        string tempRoot = Path.Combine(Path.GetTempPath(), "ExHyperV-IsoGuard-" + Guid.NewGuid().ToString("N"));
        string isoSrc = Path.Combine(tempRoot, "src");
        string isoOutDir = Path.Combine(tempRoot, "out");
        Directory.CreateDirectory(isoSrc);
        try
        {
            var req = new VmStorageAddRequest { DriveType = "DvdDrive", IsNew = true, IsoSourcePath = isoSrc, IsoOutputPath = Path.Combine(isoOutDir, "test.iso") };
            var prep = VmStorageService.PrepareAddSource(req, createIsoDirectory: false);
            Assert.IsTrue(prep.Success);
            Assert.IsFalse(Directory.Exists(isoOutDir));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public void GenerationAndSecurityDependenciesHaveActionableReasons()
    {
        foreach (var state in Enum.GetValues<VmState>())
        {
            Assert.AreEqual(state == VmState.PoweredOff, VmBootService.GetBootOrderModificationCondition(1, state).CanModify, $"gen1/{state}");
            Assert.AreEqual(state is VmState.PoweredOff or VmState.Running, VmBootService.GetBootOrderModificationCondition(2, state).CanModify, $"gen2/{state}");
            Assert.AreEqual(ApiErrorKind.Unsupported, VmBootService.GetBootOrderModificationCondition(0, state).ErrorKind, $"gen0/{state}");
        }
        var security = new VmSecurityInfo(false, "", false, false, false);
        var condition = VmSecurityService.GetModificationCondition(2, VmState.PoweredOff, security, VmSecurityService.Setting.Encryption);
        Assert.IsTrue(condition.CanModify);
        Assert.IsNull(condition.RequiredState);
        Assert.IsTrue(VmSecurityService.GetModificationCondition(2, VmState.PoweredOff, security, VmSecurityService.Setting.Tpm).CanModify);
    }

    [TestMethod]
    public void SingleStateConditionsCoverEveryPowerState()
    {
        foreach (var state in Enum.GetValues<VmState>())
        {
            foreach (var condition in new[] {
                VmBootService.GetNumLockModificationCondition(state),
                VmDisplaySettingsService.GetModificationCondition(state),
                VmMmioService.GetModificationCondition(state),
                VmNetworkService.GetMacModificationCondition(state),
                VmConsoleSupportService.GetModificationCondition(2, state),
                VmSerialPortService.GetModificationCondition(state),
                VmPowerService.GetHibernationModificationCondition(true, state),
                VmPowerService.GetBatteryModificationCondition(true, state) })
                Assert.AreEqual(state == VmState.PoweredOff, condition.CanModify, state.ToString());
            var gen1Console = VmConsoleSupportService.GetModificationCondition(1, state);
            Assert.AreEqual(ApiErrorKind.Unsupported, gen1Console.ErrorKind);
            Assert.AreEqual(ConditionReasonCode.RequiresGeneration2, gen1Console.ReasonCode);

            var shieldedConsole = VmConsoleSupportService.GetModificationCondition(2, state, shielded: true);
            Assert.IsFalse(shieldedConsole.CanModify);
            Assert.AreEqual(ApiErrorKind.InvalidState, shieldedConsole.ErrorKind);

            Assert.AreEqual(ApiErrorKind.Unsupported, VmPowerService.GetHibernationModificationCondition(false, state).ErrorKind);
            Assert.AreEqual(ApiErrorKind.Unsupported, VmPowerService.GetBatteryModificationCondition(false, state).ErrorKind);
        }
    }

    [TestMethod]
    public void PoweredOffOrRunningSwitchesBlockSavedAndTransitionalStates()
    {
        foreach (var state in Enum.GetValues<VmState>())
        {
            bool expected = state is VmState.PoweredOff or VmState.Running;
            foreach (var condition in new[]
            {
                VmPowerService.GetTurnOffOnGuestRestartModificationCondition(true, state),
                VmConsoleSupportService.GetLockOnDisconnectModificationCondition(true, state),
                VmCheckpointService.GetCheckpointsEnabledModificationCondition(true, state),
                VmGpuService.GetPartitionModificationCondition(state)
            })
            {
                Assert.AreEqual(expected, condition.CanModify, state.ToString());
                if (!expected)
                {
                    Assert.AreEqual(ApiErrorKind.InvalidState, condition.ErrorKind, state.ToString());
                    Assert.AreEqual(VmState.PoweredOff, condition.RequiredState, state.ToString());
                }
            }
            Assert.AreEqual(ApiErrorKind.Unsupported, VmPowerService.GetTurnOffOnGuestRestartModificationCondition(false, state).ErrorKind);
            Assert.AreEqual(ApiErrorKind.Unsupported, VmConsoleSupportService.GetLockOnDisconnectModificationCondition(false, state).ErrorKind);
            Assert.AreEqual(ApiErrorKind.Unsupported, VmCheckpointService.GetCheckpointsEnabledModificationCondition(false, state).ErrorKind);
        }
    }

    [TestMethod]
    public void FullScsiConditionEnforcesPowerAndSecurityInterlocksFailClosed()
    {
        foreach (var state in Enum.GetValues<VmState>())
        {
            Assert.AreEqual(ApiErrorKind.Unsupported,
                VmStorageService.GetFullScsiModificationCondition(false, 2, state, false, false, true).ErrorKind);
            Assert.AreEqual(state == VmState.PoweredOff,
                VmStorageService.GetFullScsiModificationCondition(true, 1, state, false).CanModify, $"gen1/{state}");
            Assert.AreEqual(state == VmState.PoweredOff,
                VmStorageService.GetFullScsiModificationCondition(true, 2, state, currentlyEnabled: true).CanModify, $"gen2-off/{state}");
            Assert.AreEqual(state == VmState.PoweredOff,
                VmStorageService.GetFullScsiModificationCondition(true, 2, state, false, shielded: false, vbsOptOut: true).CanModify, $"gen2-ok/{state}");
        }

        // Missing/unknown security fields MUST fail closed on Gen2 enable.
        Assert.IsFalse(VmStorageService.GetFullScsiModificationCondition(true, 2, VmState.PoweredOff, false, null, null).CanModify);
        Assert.IsFalse(VmStorageService.GetFullScsiModificationCondition(true, 2, VmState.PoweredOff, false, null, true).CanModify);
        Assert.IsFalse(VmStorageService.GetFullScsiModificationCondition(true, 2, VmState.PoweredOff, false, false, null).CanModify);
        Assert.IsFalse(VmStorageService.GetFullScsiModificationCondition(true, 2, VmState.PoweredOff, false, true, true).CanModify);
        Assert.IsFalse(VmStorageService.GetFullScsiModificationCondition(true, 2, VmState.PoweredOff, false, false, false).CanModify);
    }

    [TestMethod]
    public void NetworkAdapterAndFeatureConditionsCoverEveryPowerState()
    {
        foreach (var state in Enum.GetValues<VmState>())
        {
            bool offOnly = state == VmState.PoweredOff;
            bool offOrRunning = state is VmState.PoweredOff or VmState.Running;

            // Gen2 + legacy MUST report Unsupported BEFORE checking VmState.
            var gen2LegacyAdd = VmNetworkService.GetAddAdapterModificationCondition(2, isLegacy: true, hasStaticMac: true, state);
            Assert.IsFalse(gen2LegacyAdd.CanModify);
            Assert.AreEqual(ApiErrorKind.Unsupported, gen2LegacyAdd.ErrorKind, state.ToString());
            Assert.AreEqual(ConditionReasonCode.RequiresGeneration1, gen2LegacyAdd.ReasonCode);

            var gen2LegacyRemove = VmNetworkService.GetRemoveAdapterModificationCondition(2, isLegacy: true, state);
            Assert.IsFalse(gen2LegacyRemove.CanModify);
            Assert.AreEqual(ApiErrorKind.Unsupported, gen2LegacyRemove.ErrorKind, state.ToString());

            // Gen1 legacy & synthetic require PoweredOff.
            Assert.AreEqual(offOnly, VmNetworkService.GetAddAdapterModificationCondition(1, isLegacy: true, hasStaticMac: false, state).CanModify, state.ToString());
            Assert.AreEqual(offOnly, VmNetworkService.GetAddAdapterModificationCondition(1, isLegacy: false, hasStaticMac: false, state).CanModify, state.ToString());
            Assert.AreEqual(offOnly, VmNetworkService.GetRemoveAdapterModificationCondition(1, isLegacy: true, state).CanModify, state.ToString());
            Assert.AreEqual(offOnly, VmNetworkService.GetRemoveAdapterModificationCondition(1, isLegacy: false, state).CanModify, state.ToString());

            // Gen2 static MAC add requires PoweredOff; dynamic synthetic add/remove allow PoweredOff or Running only.
            Assert.AreEqual(offOnly, VmNetworkService.GetAddAdapterModificationCondition(2, isLegacy: false, hasStaticMac: true, state).CanModify, state.ToString());
            Assert.AreEqual(offOrRunning, VmNetworkService.GetAddAdapterModificationCondition(2, isLegacy: false, hasStaticMac: false, state).CanModify, state.ToString());
            Assert.AreEqual(offOrRunning, VmNetworkService.GetRemoveAdapterModificationCondition(2, isLegacy: false, state).CanModify, state.ToString());

            // Unrecognized generation reports Unsupported.
            Assert.AreEqual(ApiErrorKind.Unsupported, VmNetworkService.GetAddAdapterModificationCondition(0, isLegacy: false, hasStaticMac: false, state).ErrorKind);
            Assert.AreEqual(ApiErrorKind.Unsupported, VmNetworkService.GetRemoveAdapterModificationCondition(0, isLegacy: false, state).ErrorKind);

            // Legacy emulated NIC blocks offload & AllowTeaming across all states.
            foreach (string blocked in new[]
            {
                nameof(VmNetworkAdapter.VmqEnabled),
                nameof(VmNetworkAdapter.SriovEnabled),
                nameof(VmNetworkAdapter.IpsecOffloadEnabled),
                nameof(VmNetworkAdapter.TeamingAllowed)
            })
            {
                var legacyCond = VmNetworkService.GetFeatureModificationCondition(isLegacy: true, blocked, state);
                Assert.IsFalse(legacyCond.CanModify, $"{blocked}/{state}");
                Assert.AreEqual(ApiErrorKind.Unsupported, legacyCond.ErrorKind, $"{blocked}/{state}");
                Assert.AreEqual(offOrRunning, VmNetworkService.GetFeatureModificationCondition(isLegacy: false, blocked, state).CanModify, $"{blocked}/{state}");
            }

            Assert.AreEqual(offOrRunning, VmNetworkService.GetFeatureModificationCondition(isLegacy: true, nameof(VmNetworkAdapter.DhcpGuardEnabled), state).CanModify, state.ToString());
            Assert.AreEqual(offOrRunning, VmNetworkService.GetFeatureModificationCondition(isLegacy: true, nameof(VmNetworkAdapter.VlanMode), state).CanModify, state.ToString());
            Assert.AreEqual(offOrRunning, VmNetworkService.GetFeatureModificationCondition(isLegacy: true, nameof(VmNetworkAdapter.BandwidthLimitBitsPerSecond), state).CanModify, state.ToString());
        }

        Assert.AreEqual(ApiErrorKind.InvalidArgument, VmNetworkService.GetFeatureModificationCondition(false, "UnknownField", VmState.PoweredOff).ErrorKind);
    }

    [TestMethod]
    public void VtpmConditionsCoverEveryPowerStateAndInterlock()
    {
        foreach (var state in Enum.GetValues<VmState>())
        {
            Assert.AreEqual(state == VmState.PoweredOff, VmSecurityService.GetKeyChangeCondition(2, state).CanModify, state.ToString());
            Assert.AreEqual(ApiErrorKind.Unsupported, VmSecurityService.GetKeyChangeCondition(1, state).ErrorKind, state.ToString());

            Assert.AreEqual(state == VmState.PoweredOff,
                VmSecurityService.GetVtpmPolicyModificationCondition(2, state, VtpmPolicy.DisableMigration, available: true, shielded: false, tpmEnabled: false).CanModify,
                state.ToString());
            Assert.AreEqual(state == VmState.PoweredOff,
                VmSecurityService.GetVtpmPolicyModificationCondition(2, state, VtpmPolicy.BindToHostTpm, available: true, shielded: false, tpmEnabled: true).CanModify,
                state.ToString());
            Assert.AreEqual(ApiErrorKind.Unsupported,
                VmSecurityService.GetVtpmPolicyModificationCondition(1, state, VtpmPolicy.VirtualizationBasedSecurityOptOut, available: true, shielded: false, tpmEnabled: true).ErrorKind,
                state.ToString());
        }

        Assert.AreEqual(ApiErrorKind.InvalidArgument,
            VmSecurityService.GetVtpmPolicyModificationCondition(2, VmState.PoweredOff, (VtpmPolicy)99, true, false, true).ErrorKind);
        Assert.AreEqual(ApiErrorKind.InvalidState,
            VmSecurityService.GetVtpmPolicyModificationCondition(2, VmState.PoweredOff, VtpmPolicy.DisableMigration, true, shielded: true, tpmEnabled: true).ErrorKind);
        Assert.AreEqual(ApiErrorKind.Unsupported,
            VmSecurityService.GetVtpmPolicyModificationCondition(2, VmState.PoweredOff, VtpmPolicy.DisableMigration, available: false, shielded: false, tpmEnabled: true).ErrorKind);
        Assert.AreEqual(ApiErrorKind.InvalidState,
            VmSecurityService.GetVtpmPolicyModificationCondition(2, VmState.PoweredOff, VtpmPolicy.BindToHostTpm, available: true, shielded: false, tpmEnabled: false).ErrorKind);
        Assert.IsTrue(
            VmSecurityService.GetVtpmPolicyModificationCondition(2, VmState.PoweredOff, VtpmPolicy.VirtualizationBasedSecurityOptOut, available: true, shielded: false, tpmEnabled: false).CanModify);
    }

}
