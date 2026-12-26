using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using ExHyperV.Vmcx;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class VmExtendedFrameworkTests
{
    private static readonly Guid BiosDeviceType = new("87b88754-8b2d-4c5c-9b22-018a88e7c5a1");
    private static readonly Guid BiosInstanceId = new("11111111-2222-3333-4444-555555555555");

    [TestMethod]
    public void VmcxPathResolver_ResolvesDirectAndManifestVdevPaths_AndRejectsInvalidPaths()
    {
        var owner = Guid.NewGuid();
        var entries = new List<VmcxEntry>
        {
            new(owner, 0, null, "RootNode", "/", null, false),
            new(owner, 1, 0, "configuration", "/configuration", null, false),
            new(owner, 2, 1, "manifest", "/configuration/manifest", null, false),
            new(owner, 3, 2, "size", "/configuration/manifest/size", VmcxValue.Integer(1), false),
            new(owner, 4, 2, "vdev001", "/configuration/manifest/vdev001", null, false),
            new(owner, 5, 4, "device", "/configuration/manifest/vdev001/device", VmcxValue.String(BiosDeviceType.ToString("D")), false),
            new(owner, 6, 4, "flags", "/configuration/manifest/vdev001/flags", VmcxValue.Integer(0), false),
            new(owner, 7, 4, "instance", "/configuration/manifest/vdev001/instance", VmcxValue.String(BiosInstanceId.ToString("D")), false),
            new(owner, 8, 4, "name", "/configuration/manifest/vdev001/name", VmcxValue.String("Microsoft:Hyper-V:Bios Loader"), false),
        };

        string direct = VmcxPathResolver.Resolve(entries, "/configuration/settings/memory/deferred_commit");
        Assert.AreEqual("/configuration/settings/memory/deferred_commit", direct);

        string byName = VmcxPathResolver.Resolve(entries, "@vdev:name=Microsoft:Hyper-V:Bios Loader/SystemInformation/Manufacturer");
        Assert.AreEqual($"/configuration/_{BiosInstanceId:D}_/SystemInformation/Manufacturer", byName);

        string byType = VmcxPathResolver.Resolve(entries, $"@vdev:device={BiosDeviceType:B}/LinuxKernelDirect/KernelFilePath");
        Assert.AreEqual($"/configuration/_{BiosInstanceId:D}_/LinuxKernelDirect/KernelFilePath", byType);

        Assert.IsFalse(VmcxPathResolver.TryResolve(entries, "/outside/root", out _, out _));
        Assert.IsFalse(VmcxPathResolver.TryResolve(entries, "@vdev:name=MissingDevice/Flag", out _, out _));
        Assert.IsFalse(VmcxPathResolver.TryResolve(entries, "/configuration/bad[selector]/key", out _, out _));
    }

    [TestMethod]
    public void VmcxStorePatchValuesInPlace_CreatesNestedKeysUpdatesAndRemovesWithoutClobberingSiblings()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(Path.Combine(Environment.SystemDirectory, "VmDataStore.dll")))
            return;

        string tempDir = Path.Combine(Path.GetTempPath(), "ExHyperV_VmcxPatchTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string vmcxPath = Path.Combine(tempDir, "sample.vmcx");
        try
        {
            SeedMinimalValidVmcx(vmcxPath);
            var beforeDoc = VmcxDocument.Read(vmcxPath);
            Assert.AreEqual("UntouchedHostNote", beforeDoc.Find("/configuration/properties/custom_tag").Single().Value?.GetString());

            // 1. 增量打入虚拟后备内存隐藏三件套 + 自动创建 SMBIOS 子容器节点（走 @vdev:name= 逻辑路径）
            var patchResult = VmcxStore.PatchValuesInPlace(vmcxPath,
            [
                VmcxKeyPatch.Set("/configuration/settings/memory/hosting_process_name_suffix", VmcxValue.String("Win11Dev")),
                VmcxKeyPatch.Set("/configuration/settings/memory/deferred_commit", VmcxValue.Boolean(true)),
                VmcxKeyPatch.Set("/configuration/settings/memory/pin_backing_pages", VmcxValue.Boolean(true)),
                VmcxKeyPatch.Set("@vdev:name=Microsoft:Hyper-V:Bios Loader/SystemInformation/Manufacturer", VmcxValue.String("ASUS")),
                VmcxKeyPatch.Set("@vdev:name=Microsoft:Hyper-V:Bios Loader/SystemInformation/ProductName", VmcxValue.String("ROG-MAXIMUS")),
            ]);

            Assert.IsTrue(patchResult.Changed);
            Assert.AreNotEqual(patchResult.OriginalSha256, patchResult.ResultSha256);
            if (!string.IsNullOrEmpty(patchResult.BackupPath) && File.Exists(patchResult.BackupPath))
                File.Delete(patchResult.BackupPath);

            // 2. 通过按需投影器读取，验证与 VmQueryEngine 标量类型转换无缝衔接，且兄弟节点完好无损
            var afterDoc = VmcxDocument.Read(vmcxPath);
            Assert.AreEqual(0, afterDoc.Validate().Count, string.Join(", ", afterDoc.Validate()));
            Assert.AreEqual("UntouchedHostNote", afterDoc.Find("/configuration/properties/custom_tag").Single().Value?.GetString());

            var suffixField = new VmQueryField<string>("Test.MemorySuffix", "Test", "Test", VmQueryCollection.VirtualMachine,
                VmQueryEngine.VmcxSourceName, "/configuration/settings/memory/hosting_process_name_suffix");
            var deferredField = new VmQueryField<bool>("Test.DeferredCommit", "Test", "Test", VmQueryCollection.VirtualMachine,
                VmQueryEngine.VmcxSourceName, "/configuration/settings/memory/deferred_commit");
            var manufacturerField = new VmQueryField<string>("Test.Manufacturer", "Test", "Test", VmQueryCollection.VirtualMachine,
                VmQueryEngine.VmcxSourceName, "@vdev:name=Microsoft:Hyper-V:Bios Loader/SystemInformation/Manufacturer");
            var unsetField = new VmQueryField<bool>("Test.Unset", "Test", "Test", VmQueryCollection.VirtualMachine,
                VmQueryEngine.VmcxSourceName, "/configuration/settings/memory/cold_discard_hint_enabled");

            var now = DateTimeOffset.UtcNow;
            var suffixVal = (VmQueryValue<string>)VmVmcxQueryProjector.ProjectScalar(suffixField, afterDoc, now);
            Assert.AreEqual(VmQueryValueState.Available, suffixVal.State);
            Assert.AreEqual("Win11Dev", suffixVal.Value);

            var deferredVal = (VmQueryValue<bool>)VmVmcxQueryProjector.ProjectScalar(deferredField, afterDoc, now);
            Assert.AreEqual(VmQueryValueState.Available, deferredVal.State);
            Assert.IsTrue(deferredVal.Value);

            var mfgVal = (VmQueryValue<string>)VmVmcxQueryProjector.ProjectScalar(manufacturerField, afterDoc, now);
            Assert.AreEqual(VmQueryValueState.Available, mfgVal.State);
            Assert.AreEqual("ASUS", mfgVal.Value);

            var unsetVal = VmVmcxQueryProjector.ProjectScalar(unsetField, afterDoc, now);
            Assert.AreEqual(VmQueryValueState.Unavailable, unsetVal.State);

            // 3. 相同值重复提交应识别为无实际变更（零写入、零备份文件生成）
            var noopResult = VmcxStore.PatchValuesInPlace(vmcxPath,
            [
                VmcxKeyPatch.Set("/configuration/settings/memory/deferred_commit", VmcxValue.Boolean(true))
            ]);
            Assert.IsFalse(noopResult.Changed);
            Assert.IsNull(noopResult.BackupPath);

            // 4. 移除指定隐藏键后读回确认为 Unavailable
            var removeResult = VmcxStore.PatchValuesInPlace(vmcxPath,
            [
                VmcxKeyPatch.Remove("/configuration/settings/memory/pin_backing_pages")
            ]);
            Assert.IsTrue(removeResult.Changed);
            if (!string.IsNullOrEmpty(removeResult.BackupPath) && File.Exists(removeResult.BackupPath))
                File.Delete(removeResult.BackupPath);

            var afterRemoveDoc = VmcxDocument.Read(vmcxPath);
            Assert.AreEqual(0, afterRemoveDoc.Find("/configuration/settings/memory/pin_backing_pages").Count);
            Assert.AreEqual("Win11Dev", afterRemoveDoc.Find("/configuration/settings/memory/hosting_process_name_suffix").Single().Value?.GetString());
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public async Task VmVmcxSettingsPatcher_EnforcesPoweredOffAndWmiFirstTransactionOrdering()
    {
        var vmId = Guid.NewGuid();
        var steps = new List<string>();
        VmState currentState = VmState.Running;

        Task<ApiResponse<VmVmcxSettingsPatcher.VmResolvedVmcxTarget>> ResolveFakeAsync(Guid id)
        {
            steps.Add("resolve:" + currentState);
            return Task.FromResult(ApiResponse<VmVmcxSettingsPatcher.VmResolvedVmcxTarget>.Ok(
                new(id, @"C:\Fake\test.vmcx", currentState, "12.0", 2)));
        }

        // 1. 开机状态下直接拦截，既不执行 WMI 前置写入，也不触碰 .vmcx
        var runningAttempt = await VmVmcxSettingsPatcher.ExecuteOrderedOfflineTransactionAsync(
            vmId,
            [VmcxKeyPatch.Set("/configuration/settings/memory/deferred_commit", VmcxValue.Boolean(true))],
            ResolveFakeAsync,
            (_, _) => { steps.Add("patch-vmcx"); return Task.FromResult(new VmcxEditResult(@"C:\Fake\test.vmcx", true, null, "A", "B")); },
            wmiPrerequisiteStep: () => { steps.Add("wmi-write"); return Task.FromResult(ApiResponse.Ok()); });

        Assert.IsFalse(runningAttempt.Success);
        Assert.AreEqual(ApiErrorKind.InvalidState, runningAttempt.ErrorKind);
        CollectionAssert.AreEqual(new[] { "resolve:Running" }, steps);

        // 2. 关机状态下若前置 WMI 失败，立即中止，绝不继续写 .vmcx
        steps.Clear();
        currentState = VmState.PoweredOff;
        var failedWmiAttempt = await VmVmcxSettingsPatcher.ExecuteOrderedOfflineTransactionAsync(
            vmId,
            [VmcxKeyPatch.Set("/configuration/settings/memory/deferred_commit", VmcxValue.Boolean(true))],
            ResolveFakeAsync,
            (_, _) => { steps.Add("patch-vmcx"); return Task.FromResult(new VmcxEditResult(@"C:\Fake\test.vmcx", true, null, "A", "B")); },
            wmiPrerequisiteStep: () => { steps.Add("wmi-fail"); return Task.FromResult(ApiResponse.Fail("WMI rejected", kind: ApiErrorKind.InvalidArgument)); });

        Assert.IsFalse(failedWmiAttempt.Success);
        Assert.AreEqual(ApiErrorKind.InvalidArgument, failedWmiAttempt.ErrorKind);
        CollectionAssert.AreEqual(new[] { "resolve:PoweredOff", "wmi-fail" }, steps);

        // 3. 关机状态下正常保存：严格遵守 初始核验 -> WMI 先落盘 -> 二次核验仍关机 -> VMCX 局部补丁后落盘
        steps.Clear();
        var successAttempt = await VmVmcxSettingsPatcher.ExecuteOrderedOfflineTransactionAsync(
            vmId,
            [VmcxKeyPatch.Set("/configuration/settings/memory/deferred_commit", VmcxValue.Boolean(true))],
            ResolveFakeAsync,
            (_, _) => { steps.Add("patch-vmcx"); return Task.FromResult(new VmcxEditResult(@"C:\Fake\test.vmcx", true, null, "A", "B")); },
            wmiPrerequisiteStep: () => { steps.Add("wmi-ok"); return Task.FromResult(ApiResponse.Ok()); });

        Assert.IsTrue(successAttempt.Success);
        CollectionAssert.AreEqual(new[] { "resolve:PoweredOff", "wmi-ok", "resolve:PoweredOff", "patch-vmcx" }, steps);
    }

    [TestMethod]
    public void VmExtendedFeatureRegistry_GatesVerificationStagesPlatformBackingAndKernelExtension()
    {
        var x64Host = new VmProcessorService.HostCapabilities(IsIntel: true, IsArm64: false, HardwareIsolationSupported: false);
        var arm64Host = new VmProcessorService.HostCapabilities(IsIntel: false, IsArm64: true, HardwareIsolationSupported: false);
        var readyProbe = new FakeKernelProbe(available: true);
        var missingProbe = new FakeKernelProbe(available: false);

        // 1. DeadOrRejected 即使显式开启 AllowUnverifiedCandidates 也必须永久拒绝
        var deadCtx = new VmExtendedEvaluationContext(VmState.PoweredOff, "12.0", 2, x64Host, MemoryBackingType: 1, HostBuildOverride: 29531, AllowUnverifiedCandidates: true);
        Assert.IsFalse(VmExtendedFeatureRegistry.Evaluate("Wmi.ProcessorSettingData.HideHypervisorPresent", in deadCtx, readyProbe).CanModify);
        Assert.IsFalse(VmExtendedFeatureRegistry.Evaluate("Vmcx.Memory.consolidation_enabled", in deadCtx, readyProbe).CanModify);

        // 2. CandidateUnverified 在默认生产模式下自动拦截；开启实验验证开关后按真实硬件/版本/后备内存条件精确裁决
        var prodCtx = new VmExtendedEvaluationContext(VmState.PoweredOff, "12.0", 2, x64Host, MemoryBackingType: 1, HostBuildOverride: 26100, AllowUnverifiedCandidates: false);
        Assert.IsFalse(VmExtendedFeatureRegistry.Evaluate("Vmcx.Memory.hosting_process_name_suffix", in prodCtx).CanModify);

        var labPhysicalMemCtx = prodCtx with { AllowUnverifiedCandidates = true, MemoryBackingType = 0 };
        Assert.IsFalse(VmExtendedFeatureRegistry.Evaluate("Vmcx.Memory.hosting_process_name_suffix", in labPhysicalMemCtx).CanModify);

        var labVirtualMemCtx = prodCtx with { AllowUnverifiedCandidates = true, MemoryBackingType = 1 };
        Assert.IsTrue(VmExtendedFeatureRegistry.Evaluate("Vmcx.Memory.hosting_process_name_suffix", in labVirtualMemCtx).CanModify);

        // Gen2 专属 SMBIOS Type 1 字段在一代机上准确拒绝
        var gen1LabCtx = labVirtualMemCtx with { Generation = 1 };
        Assert.AreEqual(ConditionReasonCode.RequiresGeneration2,
            VmExtendedFeatureRegistry.Evaluate("Vmcx.UefiSystemInformation.Manufacturer", in gen1LabCtx).ReasonCode);

        // 3. VerifiedReady 的 KernelRuntime CPUID 动态拦截：核验 x64 要求、可选驱动探测与 Running 状态要求
        var runningX64Ctx = new VmExtendedEvaluationContext(VmState.Running, "12.0", 2, x64Host, HostBuildOverride: 26100);
        Assert.IsFalse(VmExtendedFeatureRegistry.Evaluate("KernelRuntime.Processor.CpuidInterceptOverride", in runningX64Ctx, missingProbe).CanModify);
        Assert.IsTrue(VmExtendedFeatureRegistry.Evaluate("KernelRuntime.Processor.CpuidInterceptOverride", in runningX64Ctx, readyProbe).CanModify);

        var runningArm64Ctx = runningX64Ctx with { HostCapabilities = arm64Host };
        Assert.AreEqual(ConditionReasonCode.RequiresX64,
            VmExtendedFeatureRegistry.Evaluate("KernelRuntime.Processor.CpuidInterceptOverride", in runningArm64Ctx, readyProbe).ReasonCode);

        var poweredOffX64Ctx = runningX64Ctx with { State = VmState.PoweredOff };
        Assert.IsFalse(VmExtendedFeatureRegistry.Evaluate("KernelRuntime.Processor.CpuidInterceptOverride", in poweredOffX64Ctx, readyProbe).CanModify);
    }

    private sealed class FakeKernelProbe(bool available) : IHostKernelExtensionProbe
    {
        public bool IsCpuidInterceptDriverAvailable() => available;
    }

    private static void SeedMinimalValidVmcx(string filePath)
    {
        using var apartment = new VmcxStore.Apartment();
        string xml = $"""
            <configuration>
              <properties>
                <version type="integer">3072</version>
                <custom_tag type="string">UntouchedHostNote</custom_tag>
              </properties>
              <manifest>
                <size type="integer">1</size>
                <vdev001>
                  <device type="string">{BiosDeviceType:D}</device>
                  <flags type="integer">0</flags>
                  <instance type="string">{BiosInstanceId:D}</instance>
                  <name type="string">Microsoft:Hyper-V:Bios Loader</name>
                </vdev001>
              </manifest>
              <_{BiosInstanceId:D}_>
                <VDEVVersion type="integer">256</VDEVVersion>
              </_{BiosInstanceId:D}_>
              <settings>
                <memory>
                  <bank>
                    <dynamic_memory_enabled type="bool">False</dynamic_memory_enabled>
                  </bank>
                </memory>
              </settings>
            </configuration>
            """;

        using var store = VmcxStore.CreateNewForTesting(filePath);
        using var writer = store.BeginWrite();
        store.ImportXml(Encoding.Unicode.GetBytes(xml), "");
        writer.Commit();
    }
}
