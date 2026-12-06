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
    internal static async Task RunAsync(string api, ApiCaseContext c)
    {
        switch (api)
        {
            case "VmGpuService.InspectLinuxGpuPvBundleAsync()":
                await CheckBundleAsync(c);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(api), api, null);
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
            var valid = LinuxGpuPvTests.BuildBundleZip(Path.Combine(directory.FullName, "valid.zip"), arch, version: "v0.3.0");
            var result = await c.CallAsync(() => VmGpuService.InspectLinuxGpuPvBundleAsync(valid, c.Token));
            c.Require(result.HasData, "有效包：" + result.Error);
            c.Equal((arch, "v0.3.0", 1), (result.Data!.Architecture, result.Data.Version, result.Data.KernelCount), "清单元数据");
            var corrupt = LinuxGpuPvTests.BuildBundleZip(Path.Combine(directory.FullName, "corrupt.zip"), arch, corruptProbeChecksum: true);
            var rejected = await c.CallAsync(() => VmGpuService.InspectLinuxGpuPvBundleAsync(corrupt, c.Token));
            c.Require(!rejected.HasData && rejected.ErrorKind == ApiErrorKind.InvalidArgument, "拒绝校验和错误的包");
        }
        finally { directory.Delete(true); }
    }
}
