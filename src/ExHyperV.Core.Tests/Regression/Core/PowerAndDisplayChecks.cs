using ExHyperV.ConsoleIpc;
using ExHyperV.ConsoleIpc.Tests;
using ExHyperV.Core.Tests.TestExecution;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
public sealed class PowerAndDisplayChecks
{
    [TestMethod, TestCategory("WindowsIntegration")]
    [DataRow("HostPowerPlanService.HasBattery()")]
    [DataRow("HostPowerPlanService.GetPowerPlanSubgroups()")]
    [DataRow("HostPowerPlanService.SetPowerSettingValue()")]
    public Task WindowsPowerState(string api) => RunAsync(api, new(Path.GetTempPath(), CancellationToken.None));

    internal static async Task RunAsync(string api, ApiCaseContext c)
    {
        switch (api)
        {
            case "HostPowerPlanService.HasBattery()":
                var charge = await WindowsTestCommand.RunAsync(
                    "Add-Type -AssemblyName System.Windows.Forms; [int][Windows.Forms.SystemInformation]::PowerStatus.BatteryChargeStatus | ConvertTo-Json",
                    mayMutate: false);
                int flags = charge.GetInt32();
                c.Equal(flags != 255 && (flags & 128) == 0, c.Call(HostPowerPlanService.HasBattery), "系统电池标志");
                break;
            case "HostPowerPlanService.GetPowerPlanSubgroups()":
                var plan = HostPowerPlanService.GetActivePowerPlanId() ?? throw new AssertFailedException("未找到活动电源计划");
                c.Equal(0, c.Call(() => HostPowerPlanService.GetPowerPlanSubgroups(Guid.Empty)).Count, "空计划");
                var visible = c.Call(() => HostPowerPlanService.GetPowerPlanSubgroups(plan));
                var all = c.Call(() => HostPowerPlanService.GetPowerPlanSubgroups(plan, true));
                c.Require(visible.Count > 0 && visible.All(group => group.Settings.Count > 0), "活动计划包含可见设置");
                var visibleIds = visible.SelectMany(group => group.Settings).Select(s => (s.SubgroupId, s.Id));
                var allVisibleIds = all.SelectMany(group => group.Settings).Where(s => !s.IsHidden).Select(s => (s.SubgroupId, s.Id));
                c.Sequence(allVisibleIds.Order(), visibleIds.Order(), "可见项与完整枚举中过滤出的设置一致");
                break;
            case "HostPowerPlanService.SetPowerSettingValue()":
                var id = Guid.NewGuid();
                foreach (bool dc in new[] { false, true })
                foreach (var (scheme, group, setting, parameter) in new[] {
                    (Guid.Empty, id, id, "planId"), (id, Guid.Empty, id, "subgroupId"), (id, id, Guid.Empty, "settingId") })
                {
                    var error = Assert.ThrowsExactly<ArgumentException>(() => c.Call(() =>
                        HostPowerPlanService.SetPowerSettingValue(scheme, group, setting, 1, dc)));
                    c.Equal(parameter, error.ParamName, "无效标识的参数名");
                }
                await CheckPowerWritesAsync(c);

                break;
            case "VmGpuService.InspectLinuxGpuPvBundleAsync()":
                await CheckBundleAsync(c);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(api), api, null);
        }
    }

    private static async Task CheckPowerWritesAsync(ApiCaseContext c)
    {
        // Use a fresh, inactive copy so changing the display timeout cannot affect the host.
        var active = HostPowerPlanService.GetActivePowerPlanId() ?? throw new AssertFailedException("未找到活动电源计划");
        var copy = Guid.NewGuid();
        var args = new { active, copy };
        await WindowsTestCommand.RunAsync("powercfg /duplicatescheme $a.active $a.copy | Out-Null; if ($LASTEXITCODE) {throw '复制电源计划失败'}; 'true'", args);
        try
        {
            var display = Guid.Parse("7516b95f-f776-4464-8c53-06167f40cc99");
            var timeout = Guid.Parse("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e");
            HostPowerSetting Read() => HostPowerPlanService.GetPowerPlanSubgroups(copy, true)
                .Single(g => g.Id == display).Settings.Single(s => s.Id == timeout);
            var before = Read();
            uint ac = before.AcValue == 300 ? 600u : 300u;
            uint dc = before.DcValue == 120 ? 240u : 120u;
            c.Call(() => HostPowerPlanService.SetPowerSettingValue(copy, display, timeout, ac, false));
            var afterAc = Read();
            c.Equal((ac, before.DcValue), (afterAc.AcValue, afterAc.DcValue), "只更新 AC 值");
            c.Call(() => HostPowerPlanService.SetPowerSettingValue(copy, display, timeout, dc, true));
            var afterDc = Read();
            c.Equal((ac, dc), (afterDc.AcValue, afterDc.DcValue), "只更新 DC 值");
            c.Equal(active, HostPowerPlanService.GetActivePowerPlanId(), "活动计划保持原值");
        }
        finally
        {
            await WindowsTestCommand.RunAsync("powercfg /delete $a.copy; if ($LASTEXITCODE) {throw '清理测试电源计划失败'}; 'true'", args);
        }
    }

    internal static async Task CheckModesAsync(ApiCaseContext c, bool switchMode)
    {
        using var peer = new ConsoleIpcTestPeer(false);
        using var client = new ConsoleIpcClient(peer, 1);
        var vm = Guid.NewGuid();
        var access = client.Inspect(vm, "viewer", wait: true);
        await using var session = client.Session(new() { VmId = vm }, access);
        IConsoleDisplayModes display = session;
        if (!switchMode)
        {
            var mode = c.Call(display.GetModes).Single();
            c.Equal(("desktop-1", 320, 240, 60u, 1u), (mode.Id, mode.Width, mode.Height, mode.RefreshNumerator, mode.RefreshDenominator), "已公布的模式");
            return;
        }
        c.Equal(false, c.Call(() => display.SetMode("desktop-1")).Accepted, "未连接时拒绝切换");
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.LoginCompleted += () => connected.TrySetResult();
        session.Start();
        await connected.Task.WaitAsync(TimeSpan.FromSeconds(6), c.Token);
        var unknown = c.Call(() => display.SetMode("DESKTOP-1"));
        c.Require(!unknown.Accepted && unknown.ActiveMode == null, "模式标识区分大小写");
        var result = c.Call(() => display.SetMode("desktop-1"));
        c.Require(result.Accepted, "后端接受切换");
        c.Equal("desktop-1", result.ActiveMode?.Id, "后端确认的模式");
    }

    private static async Task CheckBundleAsync(ApiCaseContext c)
    {
        var directory = Directory.CreateTempSubdirectory("ExHyperV-gpu-bundle-");
        try
        {
            string arch = LinuxGpuPvBundleService.GetTargetArchitecture();
            var valid = LinuxGpuPvTests.BuildBundleZip(Path.Combine(directory.FullName, "valid.zip"), arch);
            var result = await c.CallAsync(() => VmGpuService.InspectLinuxGpuPvBundleAsync(valid, c.Token));
            c.Require(result.HasData, "有效包：" + result.Error);
            c.Equal((arch, "v0.1.1", 1), (result.Data!.Architecture, result.Data.Version, result.Data.KernelCount), "清单元数据");
            var corrupt = LinuxGpuPvTests.BuildBundleZip(Path.Combine(directory.FullName, "corrupt.zip"), arch, corruptProbeChecksum: true);
            var rejected = await c.CallAsync(() => VmGpuService.InspectLinuxGpuPvBundleAsync(corrupt, c.Token));
            c.Require(!rejected.HasData && rejected.ErrorKind == ApiErrorKind.InvalidArgument, "拒绝校验和错误的包");
        }
        finally { directory.Delete(true); }
    }
}
