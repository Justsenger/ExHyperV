using ExHyperV.Models;
using System.Text.Json;
using System.Runtime.InteropServices;
using ExHyperV.Core.Tests.TestPlanning;
using ExHyperV.Services;
using ExHyperV.Tools;

namespace ExHyperV.Core.Tests.TestExecution;

// Each native submission has a durable phase. A process lost during submission is recovered,
// never replayed as if it had failed. The continuation owns restarting and resuming the host.
internal static class RebootApiCases
{
    internal sealed record BootValue(bool Exists, ulong Value);
    internal sealed record State(string Id, string Phase, string Boot, int Step, int[] Values, BootValue Launch,
        BootValue Scheduler, int Calls, List<string> Evidence, string? Failure = null);
    internal static bool Supports(CatalogTest p) => p.Api is "HyperVSchedulerService.SetSchedulerTypeAsync()"
        or "HyperVHostService.SetHyperVEnabledAsync()" || p.Id == "T-eb7d67479cd7d470-2";

    internal static async Task RunAsync(CatalogTest p, ApiCaseContext c)
    {
        int recordedCalls = 0, recordedEvidence = 0;
        State Capture(State value)
        {
            var captured = value with { Calls = value.Calls + c.Calls - recordedCalls, Evidence = [.. value.Evidence, .. c.Evidence.Skip(recordedEvidence)] };
            recordedCalls = c.Calls; recordedEvidence = c.Evidence.Count; return captured;
        }
        // Direct isolated workers cannot retain a parent Actions job across host restart.
        // The normal runner routes these cases to the durable continuation below.
        if (!File.Exists(Path.Combine(c.DirectoryPath, "reboot-owner.json"))) throw new InvalidOperationException("重启测试必须由持久续跑调度器执行。");
        var state = Read(c.DirectoryPath);
        if (state is null)
        {
            if (HyperVHostService.GetVmmsStatus() == 0) throw new ApiCheckSkippedException("重启测试使用预先安装的 Hyper-V 组件，当前宿主尚未安装。");
            int[] values = p.Api.StartsWith("HyperVScheduler") ? RuntimeInformation.OSArchitecture == Architecture.Arm64 ? [2] : [0, 1, 2]
                : [p.Id is "T-42830780177c3ae6-1" ? 1 : 0];
            state = new(p.Id, "Ready", await BootStampAsync(), 0, values, ReadBoot(BcdSetting.HypervisorLaunchType), ReadBoot(BcdSetting.HypervisorSchedulerType), 0, []);
            Save(c.DirectoryPath, state);
        }
        if (state.Id != p.Id) throw new InvalidDataException("重启恢复记录与测试身份冲突。");
        if (state.Phase is "Applying" or "Restoring")
        {
            // Power loss or process failure interrupted the native submission. Its outcome is uncertain.
            File.WriteAllText(Path.Combine(c.DirectoryPath, "recovery-hold.txt"), "重启续跑检测到未确认的提交阶段：" + state.Phase);
            throw new IOException("上次进程在提交阶段结束，原生结果待核验，已保留原配置与恢复材料。");
        }
        if (state.Phase is "AwaitTestBoot" or "AwaitRestoreBoot")
        {
            string boot = await BootStampAsync();
            if (boot == state.Boot) throw new RebootNeededException();
            state.Evidence.Add("已跨越宿主启动边界：" + state.Boot + " → " + boot);
            if (state.Phase == "AwaitRestoreBoot")
            {
                try
                {
                    EqualBoot(state.Launch, BcdSetting.HypervisorLaunchType); EqualBoot(state.Scheduler, BcdSetting.HypervisorSchedulerType);
                    c.Require(true, "原 BCD 已恢复，且经过重启读回核验");
                    state = Capture(state with { Phase = "Complete", Boot = boot }); Save(c.DirectoryPath, state);
                }
                catch (Exception e) { File.WriteAllText(Path.Combine(c.DirectoryPath, "recovery-hold.txt"), e.Message); throw; }
                c.Evidence.AddRange(state.Evidence);
                // Previous process API calls remain counted in the persisted state/report.
                if (state.Failure is not null) throw new ApiCheckFailureException(state.Failure);
                return;
            }
            try
            {
                await VerifyAsync(p, c, state.Values[state.Step]); state = state with { Step = state.Step + 1, Boot = boot, Phase = "Ready" };
            }
            catch (Exception e) { state = state with { Failure = e.Message, Step = state.Values.Length, Boot = boot, Phase = "Ready" }; }
            state = Capture(state); Save(c.DirectoryPath, state);
        }
        if (state.Phase == "Complete") { c.Evidence.AddRange(state.Evidence); if (state.Failure is not null) throw new ApiCheckFailureException(state.Failure); return; }
        if (state.Step < state.Values.Length && state.Failure is null)
        {
            state = state with { Phase = "Applying", Boot = await BootStampAsync() }; Save(c.DirectoryPath, state);
            try { await ApplyAsync(p, c, state.Values[state.Step]); }
            catch (Exception e)
            {
                if (File.Exists(Path.Combine(c.DirectoryPath, "recovery-hold.txt"))) throw;
                state = Capture(state with { Failure = e.Message, Step = state.Values.Length, Phase = "Ready" }); Save(c.DirectoryPath, state);
            }
            if (state.Failure is null)
            {
                state = Capture(state with { Phase = "AwaitTestBoot" }); Save(c.DirectoryPath, state); throw new RebootNeededException();
            }
        }
        state = state with { Phase = "Restoring", Boot = await BootStampAsync() }; Save(c.DirectoryPath, state);
        try
        {
            await RestoreBootAsync(BcdSetting.HypervisorLaunchType, state.Launch);
            await RestoreBootAsync(BcdSetting.HypervisorSchedulerType, state.Scheduler);
            state = Capture(state with { Phase = "AwaitRestoreBoot" }); Save(c.DirectoryPath, state);
        }
        catch (Exception e) { File.WriteAllText(Path.Combine(c.DirectoryPath, "recovery-hold.txt"), "恢复配置失败：" + e.Message); throw; }
        throw new RebootNeededException();
    }
    private static async Task ApplyAsync(CatalogTest p, ApiCaseContext c, int value)
    {
        ApiResponse result;
        if (p.Api.StartsWith("HyperVScheduler")) result = await c.CallAsync(() => HyperVSchedulerService.SetSchedulerTypeAsync(value switch { 0 => HyperVSchedulerType.Classic, 1 => HyperVSchedulerType.Core, _ => HyperVSchedulerType.Root }));
        else result = await c.CallAsync(() => HyperVHostService.SetHyperVEnabledAsync(value == 1));
        c.RequireSettled(result.ErrorKind is ApiErrorKind.OutcomeUnknown or ApiErrorKind.CleanupRequired, result.Error); c.Require(result.Success, "配置提交与读回：" + result.Error);
    }
    private static async Task VerifyAsync(CatalogTest p, ApiCaseContext c, int value)
    {
        if (p.Api.StartsWith("HyperVScheduler"))
        { var expected = value switch { 0 => HyperVSchedulerType.Classic, 1 => HyperVSchedulerType.Core, _ => HyperVSchedulerType.Root }; c.Equal(expected, c.Call(HyperVSchedulerService.GetSchedulerType), "重启后实际调度器"); c.Equal(expected, c.Call(HyperVSchedulerService.GetConfiguredSchedulerType), "重启后配置调度器"); return; }
        var deadline = DateTime.UtcNow.AddMinutes(2); (bool IsReady, bool IsInstalled, string StatusText) status;
        do { status = await c.CallAsync(HyperVHostService.GetHyperVStatusAsync); if (status.IsReady == (value == 1)) break; await Task.Delay(1000, c.Token); } while (DateTime.UtcNow < deadline);
        c.Equal(value == 1, status.IsReady, "重启后的 Hyper-V 就绪状态");
        c.Equal(value == 1, status.IsInstalled, "兼容摘要只在本次确实检查到 VMMS 后报告已安装");
        c.Equal(1, SystemBaseline.Query("SELECT Name FROM Win32_Service WHERE Name='vmms'", "root/cimv2").Count,
            "独立服务清单确认关闭启动开关后仍保留 VMMS 组件");
        var launch = ReadBoot(BcdSetting.HypervisorLaunchType); c.Require(launch.Exists && launch.Value == (ulong)value, "独立 BCD 读回");
    }
    internal static State? Read(string directory) { string path = Path.Combine(directory, "reboot-case.json"); return File.Exists(path) ? DurableJson.Read<State>(path) : null; }
    internal static async Task<bool> UndoDisableBeforeRestartAsync(string directory, string id)
    {
        // Only disabling Hyper-V is a BCD-only operation. Enabling it may also install features.
        if (id is not ("T-eb7d67479cd7d470-2" or "T-8c0edf66ce3506bf-1")
            || File.Exists(Path.Combine(directory, "recovery-hold.txt"))) return false;
        var state = Read(directory);
        if (state is not { Phase: "AwaitTestBoot", Step: 0, Values: [0] } || state.Id != id
            || await BootStampAsync() != state.Boot) return false;
        var current = ReadBoot(BcdSetting.HypervisorLaunchType);
        if (current != state.Launch)
        {
            if (!current.Exists || current.Value != 0) return false;
            await RestoreBootAsync(BcdSetting.HypervisorLaunchType, state.Launch);
        }
        EqualBoot(state.Launch, BcdSetting.HypervisorLaunchType);
        return true;
    }
    private static void Save(string directory, State state) => DurableJson.Write(Path.Combine(directory, "reboot-case.json"), state);
    internal static async Task<string> BootStampAsync() { var value = await WindowsTestCommand.RunAsync("(Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToUniversalTime().ToString('o')|ConvertTo-Json"); return value.GetString()!; }
    private static BootValue ReadBoot(BcdSetting setting) { var value = BcdStoreClient.Read(setting); if (!value.Success) throw new IOException(value.Error); return new(value.HasData, value.Data); }
    private static void EqualBoot(BootValue original, BcdSetting setting) { if (ReadBoot(setting) != original) throw new IOException("BCD 原值核验失败：" + setting); }
    private static async Task RestoreBootAsync(BcdSetting setting, BootValue value)
    {
        if (value.Exists) { var response = await BcdStoreClient.SetAsync(setting, value.Value); if (!response.Success) throw new IOException(response.Error); }
        else if (ReadBoot(setting).Exists) await WindowsTestCommand.RunAsync("$s=bcdedit /deletevalue '{current}' $a.name 2>&1;if($LASTEXITCODE){throw ($s -join ' ')};$true|ConvertTo-Json", new { name = setting == BcdSetting.HypervisorLaunchType ? "hypervisorlaunchtype" : "hypervisorschedulertype" });
        EqualBoot(value, setting);
    }
}

internal sealed class RebootNeededException : Exception;

internal static class DurableJson
{
    internal static T Read<T>(string path)
    {
        // Readers keep the previous snapshot while the writer publishes the next one.
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return JsonSerializer.Deserialize<T>(input, ResourceInspection.InspectionJson.Options)
            ?? throw new InvalidDataException("进度文件内容为空：" + path);
    }

    internal static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".new";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, value, ResourceInspection.InspectionJson.Options);
                file.Flush(true);
            }
            // A separate report viewer may briefly hold the old file without delete sharing.
            for (int attempt = 0; ; attempt++)
            {
                try { File.Move(temp, path, true); return; }
                catch (Exception e) when (attempt < 5 && (e is IOException or UnauthorizedAccessException)
                    && (e.HResult & 0xffff) is 5 or 32 or 33)
                { Thread.Sleep(25 << attempt); }
            }
        }
        finally { File.Delete(temp); }
    }
}
