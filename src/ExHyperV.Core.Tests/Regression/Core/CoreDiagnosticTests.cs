using System.ComponentModel;
using System.Management;
using System.Runtime.InteropServices;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests.Regression.Core;

[TestClass]
[TestCategory("Regression")]
public class CoreDiagnosticTests
{
    [TestMethod]
    public void Classifier_IdentifiesServiceShutdownAndRpcUnavailableAcrossCultures()
    {
        Assert.IsTrue(CoreErrorClassifier.IsServiceUnavailable((int)ManagementStatus.ShuttingDown, ApiErrorSource.Wmi));
        Assert.IsTrue(CoreErrorClassifier.IsServiceUnavailable(unchecked((int)0x800706BA), ApiErrorSource.Com));
        Assert.IsTrue(CoreErrorClassifier.IsServiceUnavailable(1062, ApiErrorSource.Win32));
        Assert.IsTrue(CoreErrorClassifier.IsServiceUnavailable(1722, ApiErrorSource.Win32));

        var wrapped = new InvalidOperationException("outer", new COMException("rpc down", unchecked((int)0x8007045B)));
        Assert.IsTrue(CoreErrorClassifier.IsServiceUnavailable(-1, ApiErrorSource.None, wrapped));
        Assert.AreEqual(CoreErrorCode.VmmsUnavailableOrShuttingDown, CoreErrorClassifier.ClassifyException(wrapped));
    }

    [TestMethod]
    public void Classifier_SeparatesWmiInvalidState5FromWin32AccessDenied5()
    {
        var wmiState5 = ApiResponse.Fail("Invalid state", 5, ApiErrorSource.Wmi, kind: ApiErrorKind.InvalidState);
        Assert.AreEqual(CoreErrorCode.InvalidState, wmiState5.DiagnosticCode);

        var win32Denied5 = ApiResponse.Fail("Access denied", 5, ApiErrorSource.Win32);
        Assert.AreEqual(CoreErrorCode.AccessDenied, win32Denied5.DiagnosticCode);

        var comDenied = new UnauthorizedAccessException();
        Assert.AreEqual(CoreErrorCode.AccessDenied, CoreErrorClassifier.ClassifyException(comDenied));

        var shuttingDown = ApiResponse.Fail("Shutting down", (int)ManagementStatus.ShuttingDown, ApiErrorSource.Wmi);
        Assert.AreEqual(CoreErrorCode.VmmsUnavailableOrShuttingDown, shuttingDown.DiagnosticCode);
        Assert.AreEqual(CoreErrorCode.OperationTimedOut, ApiResponse.Fail("Timed out", 32772, ApiErrorSource.Wmi).DiagnosticCode);
        Assert.AreEqual(CoreErrorCode.Unsupported, ApiResponse.Fail("Not supported", 32770, ApiErrorSource.Wmi, kind: ApiErrorKind.Unsupported).DiagnosticCode);
    }

    [TestMethod]
    public void Classifier_MapsStandardExceptions()
    {
        Assert.AreEqual(CoreErrorCode.OperationCancelled, CoreErrorClassifier.ClassifyException(new OperationCanceledException()));
        Assert.AreEqual(CoreErrorCode.VmmsUnavailableOrShuttingDown, CoreErrorClassifier.ClassifyException(new Win32Exception(1722)));
    }

    [TestMethod]
    public void Classifier_ExtractsLanguageNeutralEmbeddedHResultsFromWmiDescriptions()
    {
        var outOfMem = ApiResponse.Fail(
            "\"test\"无法初始化内存: 内存资源不足，无法完成此操作。(0x8007000E)。",
            32768,
            ApiErrorSource.Wmi,
            kind: ApiErrorKind.OperationFailed);
        Assert.AreEqual(CoreErrorCode.InsufficientMemory, outOfMem.DiagnosticCode);

        var notSupported = ApiResponse.Fail(
            "\"test\"无法启动工作进程: The request is not supported.  (0x80070032)。",
            32768,
            ApiErrorSource.Wmi);
        Assert.AreEqual(CoreErrorCode.Unsupported, notSupported.DiagnosticCode);

        Assert.AreEqual(CoreErrorCode.FileInUse, ApiResponse.Fail("Disk locked (0x80070020)", 32768, ApiErrorSource.Wmi).DiagnosticCode);
        Assert.AreEqual(CoreErrorCode.FileNotFound, ApiResponse.Fail("Missing vhdx (0x80070002)", 32768, ApiErrorSource.Wmi).DiagnosticCode);
        Assert.AreEqual(CoreErrorCode.DiskFull, ApiResponse.Fail("No space (0x80070070)", 32768, ApiErrorSource.Wmi).DiagnosticCode);
    }

    [TestMethod]
    public void MemorySgx_AllowsDisablingWhenAlreadyEnabledOnNonIntelAndBlocksReEnabling()
    {
        var nonIntelHost = new VmProcessorService.HostCapabilities(IsIntel: false, IsArm64: true, HardwareIsolationSupported: false);
        var intelHost = new VmProcessorService.HostCapabilities(IsIntel: true, IsArm64: false, HardwareIsolationSupported: false);

        var currentlyOff = new VmMemorySettings
        {
            Startup = 2048,
            SgxEnabled = false,
            SupportedProps = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "VirtualQuantity", "SgxEnabled" }
        };
        var enableAttempt = new VmMemorySettings { Startup = 2048, SgxEnabled = true };
        var blockedOnNonIntel = VmMemoryService.ValidateMemoryChange(currentlyOff, enableAttempt, VmState.PoweredOff, host: nonIntelHost);
        Assert.IsFalse(blockedOnNonIntel.Success);

        var allowedOnIntel = VmMemoryService.ValidateMemoryChange(currentlyOff, enableAttempt, VmState.PoweredOff, host: intelHost);
        Assert.IsTrue(allowedOnIntel.Success);

        var currentlyOn = new VmMemorySettings
        {
            Startup = 2048,
            SgxEnabled = true,
            SupportedProps = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "VirtualQuantity", "SgxEnabled" }
        };
        var disableAttempt = new VmMemorySettings { Startup = 2048, SgxEnabled = false };
        var escapeDisableAllowed = VmMemoryService.ValidateMemoryChange(currentlyOn, disableAttempt, VmState.PoweredOff, host: nonIntelHost);
        Assert.IsTrue(escapeDisableAllowed.Success);
    }

    [TestMethod]
    public async Task PowerWorkflow_RetainsDiagnosedStartErrorsWithoutStaleDeviceProbes()
    {
        var failures = new List<string>();
        await PowerWorkflowChecks.Run((ok, name) => { if (!ok) failures.Add(name); });
        Assert.AreEqual(0, failures.Count, string.Join(", ", failures));

        var vmId = Guid.NewGuid();
        var backend = new PowerWorkflowChecks.Backend();
        backend.Gpus.Add(new VmGpuRepairService.StaleGpuPartition(vmId, 1, Guid.NewGuid().ToString("D"), "old", null));
        backend.Disks.Add(new VmStorageAttachment { DiskNumber = 1 });
        backend.Execute = () => Task.FromResult(ApiResponse.Fail(
            "Insufficient host memory (0x8007000E)",
            32768,
            ApiErrorSource.Wmi,
            kind: ApiErrorKind.OperationFailed));

        var session = new VmPowerOperationSession(vmId, VmPowerAction.Start, backend, "test");
        await session.AdvanceAsync();

        Assert.AreEqual(VmPowerOperationStage.Failed, session.Stage);
        Assert.AreEqual(CoreErrorCode.InsufficientMemory, session.Failure?.DiagnosticCode);
        Assert.AreEqual(0, backend.GpuQueries);
        Assert.AreEqual(0, backend.DiskQueries);
    }


    [TestMethod]
    public void ProcessorConditions_ReturnAccurateReasonCodesInsteadOfUnsupportedVersion()
    {
        var settings = new VmProcessorSettings
        {
            Count = 2,
            SmtMode = SmtMode.Inherit,
            ApicMode = VmApicMode.Default,
            LpiMode = LpiMode.Default,
            PageShatterMode = PageShatterMode.Default,
            EnablePerfmonPmu = false,
            EnablePerfmonPebs = false,
            EnablePerfmonIpt = false,
            HardwareIsolationExtensionsEnabled = false,
            SupportedProps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "ApicMode",
                "LpiMode",
                "EnablePerfmonPmu",
                "EnablePerfmonPebs",
                "ExtendedVirtualizationExtensions",
                "VirtualQuantity"
            },
        };

        var armHost = new VmProcessorService.HostCapabilities(IsIntel: false, IsArm64: true, HardwareIsolationSupported: false);
        var intelHost = new VmProcessorService.HostCapabilities(IsIntel: true, IsArm64: false, HardwareIsolationSupported: false);
        var amdHost = new VmProcessorService.HostCapabilities(IsIntel: false, IsArm64: false, HardwareIsolationSupported: false);

        var apicOnArm = VmProcessorService.GetModificationCondition(settings, nameof(VmProcessorSettings.ApicMode), VmState.PoweredOff, armHost);
        Assert.IsFalse(apicOnArm.CanModify);
        Assert.AreEqual(ConditionReasonCode.RequiresX64, apicOnArm.ReasonCode);

        var lpiOnIntel = VmProcessorService.GetModificationCondition(settings, nameof(VmProcessorSettings.LpiMode), VmState.PoweredOff, intelHost);
        Assert.IsFalse(lpiOnIntel.CanModify);
        Assert.AreEqual(ConditionReasonCode.RequiresArm64, lpiOnIntel.ReasonCode);

        var pmuOnAmd = VmProcessorService.GetModificationCondition(settings, nameof(VmProcessorSettings.EnablePerfmonPmu), VmState.PoweredOff, amdHost);
        Assert.IsFalse(pmuOnAmd.CanModify);
        Assert.AreEqual(ConditionReasonCode.RequiresIntel, pmuOnAmd.ReasonCode);

        var hwIso = VmProcessorService.GetModificationCondition(settings, nameof(VmProcessorSettings.HardwareIsolationExtensionsEnabled), VmState.PoweredOff, amdHost);
        Assert.IsFalse(hwIso.CanModify);
        Assert.AreEqual(ConditionReasonCode.RequiresHardwareIsolation, hwIso.ReasonCode);

        var pebsWithoutPmu = VmProcessorService.GetModificationCondition(settings, nameof(VmProcessorSettings.EnablePerfmonPebs), VmState.PoweredOff, intelHost);
        Assert.IsFalse(pebsWithoutPmu.CanModify);
        Assert.AreEqual(ConditionReasonCode.RequiresPerfmonPmu, pebsWithoutPmu.ReasonCode);

        var countWhileRunning = VmProcessorService.GetModificationCondition(settings, nameof(VmProcessorSettings.Count), VmState.Running, intelHost);
        Assert.IsFalse(countWhileRunning.CanModify);
        Assert.AreEqual(ConditionReasonCode.PoweredOffRequired, countWhileRunning.ReasonCode);

        var missingFreq = VmProcessorService.GetModificationCondition(settings, nameof(VmProcessorSettings.PerfCpuFreqCapMhz), VmState.PoweredOff, intelHost);
        Assert.IsFalse(missingFreq.CanModify);
        Assert.AreEqual(ConditionReasonCode.HostSettingMissing, missingFreq.ReasonCode);
    }

    [TestMethod]
    [DataRow("Intel", true, false, false)]
    [DataRow("ARM64", false, true, false)]
    [DataRow("AMD", false, false, true)]
    public void ProcessorConditions_EnforceAmdPlatformGateForL3AndClusterSettings(
        string platform, bool isIntel, bool isArm64, bool canModify)
    {
        const VmState state = VmState.PoweredOff;
        const string vmVersion = "12.0";
        var host = new VmProcessorService.HostCapabilities(IsIntel: isIntel, IsArm64: isArm64, HardwareIsolationSupported: false);
        var current = new VmProcessorSettings
        {
            Count = 4,
            SupportedProps = new HashSet<string>(StringComparer.Ordinal)
            {
                "MaxProcessorCountPerL3",
                "MaxClusterCountPerSocket",
                "L3ProcessorDistributionPolicy"
            }
        };
        (string Property, Action<VmProcessorSettings> Apply)[] changes =
        [
            (nameof(VmProcessorSettings.MaxProcessorCountPerL3), settings => settings.MaxProcessorCountPerL3 = 4u),
            (nameof(VmProcessorSettings.MaxClusterCountPerSocket), settings => settings.MaxClusterCountPerSocket = 2u),
            (nameof(VmProcessorSettings.L3DistributionPolicy), settings => settings.L3DistributionPolicy = L3DistributionPolicy.LargeToSmall)
        ];
        var workspace = VmWorkspaceService.EvaluateConditions(new VmWorkspaceConditionInput
        {
            State = state,
            ConfigurationVersion = vmVersion,
            IsIntelHost = host.IsIntel,
            IsArm64Host = host.IsArm64,
            HardwareIsolationSupported = host.HardwareIsolationSupported,
            ProcessorSettings = current
        });

        var expectedError = canModify ? ApiErrorKind.None : ApiErrorKind.Unsupported;
        var expectedReasonCode = canModify ? ConditionReasonCode.None : ConditionReasonCode.RequiresAmd;
        var combined = new VmProcessorSettings { Count = current.Count };
        foreach (var (property, apply) in changes)
        {
            string context = $"{platform}: {property}";
            var condition = VmProcessorService.GetModificationCondition(current, property, state, host, vmVersion);
            Assert.AreEqual(canModify, condition.CanModify, context);
            Assert.AreEqual(expectedError, condition.ErrorKind, context);
            Assert.AreEqual(expectedReasonCode, condition.ReasonCode, context);
            Assert.AreEqual(!canModify, condition.IsHardUnsupported, context);

            var requested = new VmProcessorSettings { Count = current.Count };
            apply(requested);
            var validation = VmProcessorService.ValidateProcessorChange(current, requested, state, host, vmVersion);
            Assert.AreEqual(canModify, validation.Success, context);
            Assert.AreEqual(expectedError, validation.ErrorKind, context);
            apply(combined);

            var field = workspace.Fields[$"Processor.{property}"];
            Assert.IsTrue(field.Available, context);
            Assert.AreEqual(canModify, field.CanModify, context);
            Assert.AreEqual(expectedReasonCode, field.ReasonCode, context);
            Assert.AreEqual(!canModify, field.IsHardUnsupported, context);
            if (canModify) Assert.IsNull(field.Reason, context);
            else Assert.IsFalse(string.IsNullOrWhiteSpace(field.Reason), context);
        }

        var combinedValidation = VmProcessorService.ValidateProcessorChange(current, combined, state, host, vmVersion);
        Assert.AreEqual(canModify, combinedValidation.Success, platform);
        Assert.AreEqual(expectedError, combinedValidation.ErrorKind, platform);
    }

    [TestMethod]
    public void Classifier_AppliesEmpiricalFaultMatrixSignaturesWithoutCrossMisclassification()
    {
        // NET-01: Missing virtual switch emits WMI 32788 + 0x800705AA; must NOT be misclassified as InsufficientMemory.
        var net01 = ApiResponse.Fail(
            "\"vm\"在连接到虚拟网络时，无法分配资源: 系统资源不足，无法完成请求的服务。 (0x800705AA) 。以太网交换机可能不存在。",
            32788,
            ApiErrorSource.Wmi,
            kind: ApiErrorKind.OperationFailed);
        Assert.AreEqual(CoreErrorCode.VirtualSwitchNotFound, net01.DiagnosticCode);

        // MEM-01 / GPU-03: Insufficient host RAM emits WMI 32778 + 0x8007000E.
        var mem01 = ApiResponse.Fail(
            "系统内存不足，无法启动虚拟机 vm，需要内存大小 32768 MB。 (0x8007000E)。",
            32778,
            ApiErrorSource.Wmi,
            kind: ApiErrorKind.OperationFailed);
        Assert.AreEqual(CoreErrorCode.InsufficientMemory, mem01.DiagnosticCode);

        // MEM-09: SGX/unsupported hardware feature emits WMI 32768 + 0xC0350005.
        var mem09 = ApiResponse.Fail(
            "\"vm\"无法启动工作进程: 虚拟机监控程序无法执行此操作，因为指定的参数无效。 (0xC0350005)。",
            32768,
            ApiErrorSource.Wmi,
            kind: ApiErrorKind.OperationFailed);
        Assert.AreEqual(CoreErrorCode.Unsupported, mem09.DiagnosticCode);

        // STO-05: Missing differencing parent emits WMI 32779 + 0xC03A000D (must beat 0x80070002 / generic FileNotFound).
        var sto05 = ApiResponse.Fail(
            "虚拟硬盘的链已断开。系统无法找到差异磁盘的父级虚拟硬盘。(0xC03A000D) (0x80070002)",
            32779,
            ApiErrorSource.Wmi,
            kind: ApiErrorKind.OperationFailed);
        Assert.AreEqual(CoreErrorCode.DifferencingParentNotFound, sto05.DiagnosticCode);

        // BOOT-02 / STO-01 / STO-02 / STO-03 language-neutral numeric WMI fallbacks without English/Chinese text dependence.
        Assert.AreEqual(CoreErrorCode.NotFound, ApiResponse.Fail("Synchronous 0x80070490", 32771, ApiErrorSource.Wmi).DiagnosticCode);
        Assert.AreEqual(CoreErrorCode.FileNotFound, ApiResponse.Fail("missing", 32779, ApiErrorSource.Wmi).DiagnosticCode);
        Assert.AreEqual(CoreErrorCode.FileInUse, ApiResponse.Fail("locked", 32774, ApiErrorSource.Wmi).DiagnosticCode);
        Assert.AreEqual(CoreErrorCode.DiskFull, ApiResponse.Fail("full", 32794, ApiErrorSource.Wmi).DiagnosticCode);
    }

    [TestMethod]
    public async Task ProcessorValidationAndPowerSession_MatchFaultMatrixContracts()
    {
        var intelHost = new VmProcessorService.HostCapabilities(IsIntel: true, IsArm64: false, HardwareIsolationSupported: false);
        var current = new VmProcessorSettings { Count = 4, Limit = 100000, RelativeWeight = 100, SmtMode = SmtMode.Inherit };

        var invalidSmt = VmProcessorService.ValidateProcessorChange(
            current,
            new VmProcessorSettings { Count = 4, Limit = 100000, RelativeWeight = 100, SmtMode = (SmtMode)3 },
            VmState.PoweredOff,
            intelHost);
        Assert.IsFalse(invalidSmt.Success);
        Assert.AreEqual(ApiErrorKind.InvalidArgument, invalidSmt.ErrorKind);

        var invalidLimit = VmProcessorService.ValidateProcessorChange(
            current,
            new VmProcessorSettings { Count = 4, Limit = 200000, RelativeWeight = 100, SmtMode = SmtMode.Inherit },
            VmState.PoweredOff,
            intelHost);
        Assert.IsFalse(invalidLimit.Success);
        Assert.AreEqual(ApiErrorKind.InvalidArgument, invalidLimit.ErrorKind);

        var vmId = Guid.NewGuid();
        var backend = new PowerWorkflowChecks.Backend();
        backend.Gpus.Add(new VmGpuRepairService.StaleGpuPartition(vmId, 0, Guid.NewGuid().ToString("D"), "old", null));
        backend.Execute = () => Task.FromResult(ApiResponse.Fail("Missing switch (0x800705AA)", 32788, ApiErrorSource.Wmi));

        var session = new VmPowerOperationSession(vmId, VmPowerAction.Start, backend, "net01");
        await session.AdvanceAsync();

        Assert.AreEqual(VmPowerOperationStage.Failed, session.Stage);
        Assert.AreEqual(CoreErrorCode.VirtualSwitchNotFound, session.Failure?.DiagnosticCode);
        Assert.AreEqual(0, backend.GpuQueries);
        Assert.AreEqual(0, backend.DiskQueries);

        var gen1VmId = Guid.NewGuid();
        var gen1Backend = new PowerWorkflowChecks.Backend();
        gen1Backend.Gpus.Add(new VmGpuRepairService.StaleGpuPartition(gen1VmId, 0, Guid.NewGuid().ToString("D"), "old", null));
        gen1Backend.Execute = () => Task.FromResult(
            ApiResponse.Fail("Firmware DLL missing (0x80070002)", 32779, ApiErrorSource.Wmi)
                .WithDiagnostic(CoreErrorCode.StartFailedGen1OnArm64));

        var gen1Session = new VmPowerOperationSession(gen1VmId, VmPowerAction.Start, gen1Backend, "arm-gen1");
        await gen1Session.AdvanceAsync();

        Assert.AreEqual(VmPowerOperationStage.Failed, gen1Session.Stage);
        Assert.AreEqual(CoreErrorCode.StartFailedGen1OnArm64, gen1Session.Failure?.DiagnosticCode);
        Assert.AreEqual(0, gen1Backend.GpuQueries);
        Assert.AreEqual(0, gen1Backend.DiskQueries);

        var armHost = new VmProcessorService.HostCapabilities(IsIntel: false, IsArm64: true, HardwareIsolationSupported: false);
        var invalidLpi = VmProcessorService.ValidateProcessorChange(
            current,
            new VmProcessorSettings { Count = 4, Limit = 100000, RelativeWeight = 100, LpiMode = (LpiMode)99 },
            VmState.PoweredOff,
            armHost);
        Assert.IsFalse(invalidLpi.Success);
        Assert.AreEqual(ApiErrorKind.InvalidArgument, invalidLpi.ErrorKind);
    }

    [TestMethod]
    public async Task HostMemoryAndCaseInsensitiveProcessorSnapshot_WorkCleanly()
    {
        var hostMem = HostSystemInfoService.TryReadHostMemoryMiB();
        Assert.IsNotNull(hostMem);
        Assert.IsTrue(hostMem.Value.TotalMiB > 0);
        Assert.IsTrue(hostMem.Value.AvailableMiB >= 0 && hostMem.Value.AvailableMiB <= hostMem.Value.TotalMiB);

        Assert.IsNull(await VmProcessorService.GetHostMaxVirtualCpuCountAsync(Guid.Empty));

        var rawMixedCase = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["VirtualQuantity"] = 4UL,
            ["Reservation"] = 0UL,
            ["Limit"] = 100000UL,
            ["Weight"] = 100U,
            ["AllowACountMCount"] = null
        };
        var snapshot = VmProcessorService.MapProcessorSnapshot(new VmProcessorSettings { Count = 4 }, rawMixedCase);
        Assert.AreEqual(VmQueryValueState.Unavailable, snapshot.States[nameof(VmProcessorSettings.AllowAcountMcount)]);

        var enriched = ApiResponse.Fail("Out of memory (0x8007000E)", 32768, ApiErrorSource.Wmi)
            .WithDiagnostic(CoreErrorCode.InsufficientMemory, "16384", "6000", "15975", "10384");
        Assert.AreEqual(CoreErrorCode.InsufficientMemory, enriched.DiagnosticCode);
        CollectionAssert.AreEqual(new[] { "16384", "6000", "15975", "10384" }, enriched.DiagnosticArgs.ToArray());

        var emptyPreview = await VmProcessorService.GetVmProcessorAsync(Guid.Empty, includePreviewSettings: true);
        Assert.IsFalse(emptyPreview.Success);
        Assert.AreEqual(ApiErrorKind.InvalidArgument, emptyPreview.ErrorKind);

        var nativeCoreTypes = HostCpuEtwNative.ReadCoreTypesByGroupBit();
        foreach (var (key, expectedType) in nativeCoreTypes)
            Assert.AreEqual(expectedType, HyperVCpuMonitorService.GetCoreType(key.Bit + key.Group * 64));
        Assert.AreEqual(CpuCoreType.Unknown, HyperVCpuMonitorService.GetCoreType(-1));
        Assert.AreEqual(CpuCoreType.Unknown, HyperVCpuMonitorService.GetCoreType(int.MaxValue));
    }

    [TestMethod]
    public void Classifier_DoesNotMisclassifyRamOrGenericResourceAllocationFailuresAsMissingSwitch()
    {
        var zhRam = ApiResponse.Fail(
            "\"test\"无法分配 3584 MB 的 RAM: Insufficient system resources exist to complete the requested service. (0x800705AA)。",
            32788,
            ApiErrorSource.Wmi,
            kind: ApiErrorKind.OperationFailed);
        Assert.AreEqual(CoreErrorCode.InsufficientMemory, zhRam.DiagnosticCode);

        var enRamWithGenericCode = ApiResponse.Fail(
            "\"test\" unable to allocate 3584 MB of RAM: Insufficient system resources exist to complete the requested service. (0x800705AA)",
            32768,
            ApiErrorSource.Wmi,
            kind: ApiErrorKind.OperationFailed);
        Assert.AreEqual(CoreErrorCode.InsufficientMemory, enRamWithGenericCode.DiagnosticCode);

        var wordBoundaryParam = ApiResponse.Fail(
            "Invalid parameter value while allocating device resource (0x800705AA)",
            32788,
            ApiErrorSource.Wmi,
            kind: ApiErrorKind.OperationFailed);
        Assert.AreEqual(CoreErrorCode.MethodFailed, wordBoundaryParam.DiagnosticCode);

        var genericMmio = ApiResponse.Fail(
            "\"test\"无法分配 PCI/MMIO 资源: Insufficient system resources exist to complete the requested service. (0x800705AA)",
            32788,
            ApiErrorSource.Wmi,
            kind: ApiErrorKind.OperationFailed);
        Assert.AreEqual(CoreErrorCode.MethodFailed, genericMmio.DiagnosticCode);

        var empty32788 = ApiResponse.Fail("", 32788, ApiErrorSource.Wmi, kind: ApiErrorKind.OperationFailed);
        Assert.AreEqual(CoreErrorCode.MethodFailed, empty32788.DiagnosticCode);

        var switchMissingWithoutHr = ApiResponse.Fail(
            "Failed to allocate virtual switch port resource.",
            32788,
            ApiErrorSource.Wmi,
            kind: ApiErrorKind.OperationFailed);
        Assert.AreEqual(CoreErrorCode.VirtualSwitchNotFound, switchMissingWithoutHr.DiagnosticCode);
    }

    [TestMethod]
    public void VmPowerService_TryExtractVirtualSwitchId_ParsesSwitchReferencesSafely()
    {
        Assert.AreEqual(
            "C08CB7B8-9B3C-408E-8E30-5E16A3AEB444",
            VmPowerService.TryExtractVirtualSwitchId(
                @"\\HOST\root\virtualization\v2:Msvm_VirtualEthernetSwitch.CreationClassName=""Msvm_VirtualEthernetSwitch"",Name=""C08CB7B8-9B3C-408E-8E30-5E16A3AEB444"""));
        Assert.AreEqual(
            "11111111-2222-3333-4444-555555555555",
            VmPowerService.TryExtractVirtualSwitchId(
                @"Msvm_VirtualEthernetSwitch.Name=""11111111-2222-3333-4444-555555555555"",CreationClassName=""Msvm_VirtualEthernetSwitch"""));
        Assert.IsNull(VmPowerService.TryExtractVirtualSwitchId(
            @"\\HOST\root\virtualization\v2:Msvm_ComputerSystem.CreationClassName=""Msvm_ComputerSystem"",Name=""HOST"""));
        Assert.IsNull(VmPowerService.TryExtractVirtualSwitchId(""));
        Assert.IsNull(VmPowerService.TryExtractVirtualSwitchId(null));
    }

    [TestMethod]
    public async Task VmPowerService_MaintenanceTurnOffWaitsForTheNativeResult()
    {
        var receipt = new TaskCompletionSource<ApiResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = new List<ushort>();
        var backend = new VmPowerService.PowerActionBackend(state =>
        {
            requests.Add(state);
            return receipt.Task;
        }, () => throw new AssertFailedException("Unexpected emergency turn-off"),
           () => throw new AssertFailedException("Unexpected start"), () => { });

        var operation = VmPowerService.ExecuteControlActionForVmAsync(
            Guid.NewGuid(), VmPowerAction.TurnOff, backend, requireSettledTurnOff: true);
        CollectionAssert.AreEqual(new ushort[] { 3 }, requests.ToArray());
        Assert.IsFalse(operation.IsCompleted);
        var nativeFailure = ApiResponse.Fail("The Hyper-V job failed");
        receipt.SetResult(nativeFailure);
        Assert.AreSame(nativeFailure, await operation.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [TestMethod]
    public async Task VmPowerService_CoalescesConcurrentStartsAndAllowsBypassForTurnOff()
    {
        var vmId = Guid.NewGuid();
        int startInvocations = 0;
        var firstStartEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstStart = new TaskCompletionSource<ApiResponse>(TaskCreationOptions.RunContinuationsAsynchronously);

        var coalescedBackend = new VmPowerService.PowerActionBackend(
            _ => Task.FromResult(ApiResponse.Ok()),
            () => Task.FromResult(ApiResponse.Ok()),
            () =>
            {
                Interlocked.Increment(ref startInvocations);
                firstStartEntered.TrySetResult();
                return releaseFirstStart.Task;
            },
            () => { });

        var start1 = VmPowerService.ExecuteControlActionForVmAsync(
            vmId,
            VmPowerAction.Start,
            coalescedBackend,
            () => Task.FromResult<VmPowerService.VmRuntimeState?>(new VmPowerService.VmRuntimeState(3, 0)));
        await firstStartEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var start2 = VmPowerService.ExecuteControlActionForVmAsync(
            vmId,
            VmPowerAction.Start,
            coalescedBackend,
            () => Task.FromResult<VmPowerService.VmRuntimeState?>(new VmPowerService.VmRuntimeState(3, 0)));

        releaseFirstStart.SetResult(ApiResponse.Fail("transient failure"));
        var results = await Task.WhenAll(start1, start2);

        Assert.AreEqual(1, startInvocations);
        Assert.IsFalse(results[0].Success);
        Assert.IsFalse(results[1].Success);

        // Once the failed Start completes, a subsequent Start must run fresh rather than returning the stale failure.
        var freshBackend = new VmPowerService.PowerActionBackend(
            _ => Task.FromResult(ApiResponse.Ok()),
            () => Task.FromResult(ApiResponse.Ok()),
            () =>
            {
                Interlocked.Increment(ref startInvocations);
                return Task.FromResult(ApiResponse.Ok());
            },
            () => { });
        var retry = await VmPowerService.ExecuteControlActionForVmAsync(
            vmId,
            VmPowerAction.Start,
            freshBackend,
            () => Task.FromResult<VmPowerService.VmRuntimeState?>(new VmPowerService.VmRuntimeState(3, 0)));
        Assert.IsTrue(retry.Success);
        Assert.AreEqual(2, startInvocations);

        // If runtime state is already Running (EnabledState == 2), Start short-circuits without invoking WMI Start.
        var alreadyRunning = await VmPowerService.ExecuteControlActionForVmAsync(
            vmId,
            VmPowerAction.Start,
            freshBackend,
            () => Task.FromResult<VmPowerService.VmRuntimeState?>(new VmPowerService.VmRuntimeState(2, 1234)));
        Assert.IsTrue(alreadyRunning.Success);
        Assert.AreEqual(2, startInvocations);

        // TurnOff must not wait behind a blocked non-TurnOff action on the same VM gate.
        var stopEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStop = new TaskCompletionSource<ApiResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var turnOffBackend = new VmPowerService.PowerActionBackend(
            _ =>
            {
                stopEntered.TrySetResult();
                return releaseStop.Task;
            },
            () => Task.FromResult(ApiResponse.Ok()),
            () => Task.FromResult(ApiResponse.Ok()),
            () => { });

        var stopTask = VmPowerService.ExecuteControlActionForVmAsync(vmId, VmPowerAction.Stop, turnOffBackend);
        await stopEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var turnOffTask = VmPowerService.ExecuteControlActionForVmAsync(vmId, VmPowerAction.TurnOff, turnOffBackend);
        var turnOffResult = await turnOffTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(turnOffResult.Success);
        Assert.IsFalse(stopTask.IsCompleted);

        releaseStop.SetResult(ApiResponse.Ok());
        Assert.IsTrue((await stopTask).Success);
    }
}
