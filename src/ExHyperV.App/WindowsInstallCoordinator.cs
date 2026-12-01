using System.Collections.Concurrent;
using ExHyperV.Services;

namespace ExHyperV.App;

// Core owns power, guest observation and cleanup. The app owns one status subscription
// per VM across page navigation. Only non-secret snapshots are retained.
internal static class WindowsInstallCoordinator
{
    internal sealed record Snapshot(Guid VmId, WindowsInstallStatus? Status, bool Failed, bool ServerCore, string? Error = null);
    private static readonly ConcurrentDictionary<Guid, Snapshot> snapshots = new();
    private static readonly ConcurrentDictionary<Guid, byte> watching = new();
    private static readonly CancellationTokenSource shutdownCts = new();
    internal static event Action<Snapshot>? Changed;

    internal static void Shutdown() => shutdownCts.Cancel();

    internal static bool Active(WindowsInstallStatus? s) => s != null &&
        s.Phase is not (WindowsInstallPhase.Completed or WindowsInstallPhase.Exited);

    internal static Snapshot? Current(Guid vm) => snapshots.GetValueOrDefault(vm);

    internal static Task RecoverOnLaunchAsync() => Task.Run(async () =>
    {
        var token = shutdownCts.Token;
        if (token.IsCancellationRequested) return;
        try
        {
            await using var query = new VmQueryService();
            var inventory = await query.QueryAsync(new VmQueryRequest((VmQueryField[])[VmIdentityFields.Name]), token).WaitAsync(token);
            if (inventory.HasData)
                await RecoverAsync(inventory.Data.VirtualMachines.Select(row => Guid.Parse(row.Key))).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // VMMS may still be starting at logon. The VM page also requests recovery on inventory refresh.
        }
    });

    internal static void Start(Guid vm, bool serverCore, Func<Task<WindowsInstallStatus>> start)
    {
        if (shutdownCts.IsCancellationRequested || !watching.TryAdd(vm, 0)) return;
        Publish(new(vm, null, false, serverCore));
        _ = BeginAsync(vm, start, serverCore);
    }

    internal static Task RecoverAsync(IEnumerable<Guid> machines)
    {
        var ids = machines.ToArray();
        var token = shutdownCts.Token;
        if (token.IsCancellationRequested) return Task.CompletedTask;
        return Task.Run(() =>
        {
            foreach (var vm in ids)
            {
                if (token.IsCancellationRequested) break;
                if (watching.ContainsKey(vm)) continue;
                WindowsInstallStatus? state;
                try { state = WindowsUnattendedInstallService.GetStatus(vm); }
                catch (Exception ex) { Publish(new(vm, null, true, false, ex.Message)); continue; }
                if (!Active(state) || !watching.TryAdd(vm, 0)) continue;
                Publish(new(vm, state, false, state!.IsServerCore, state.Error));
                _ = BeginAsync(vm, () => WindowsUnattendedInstallService.AttachOrRecoverAsync(vm), state.IsServerCore);
            }
        });
    }

    internal static async Task DismissFailedAsync(Guid vm)
    {
        watching.TryRemove(vm, out _);
        try
        {
            if (WindowsUnattendedInstallService.GetStatus(vm) != null)
                await WindowsUnattendedInstallService.ExitInstallAsync(vm).WaitAsync(shutdownCts.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 用户已决定退出并自行处理，清理失败不应阻断返回虚拟机列表。
        }
        snapshots.TryRemove(vm, out _);
    }

    internal static async Task RetryAsync(Guid vm)
    {
        if (shutdownCts.IsCancellationRequested) return;
        try
        {
            var status = await WindowsUnattendedInstallService.RetryCleanupAsync(vm).WaitAsync(shutdownCts.Token).ConfigureAwait(false);
            Publish(new(vm, status, false, status.IsServerCore, status.Error));
            if (Active(status) && !shutdownCts.IsCancellationRequested && watching.TryAdd(vm, 0)) _ = WatchAsync(vm, status.IsServerCore);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var current = Current(vm);
            Publish(new(vm, current?.Status, true, current?.ServerCore ?? false, ex.Message));
        }
    }

    private static async Task BeginAsync(Guid vm, Func<Task<WindowsInstallStatus>>? begin, bool serverCore)
    {
        try
        {
            var pending = begin!();
            begin = null; // release the credential-bearing submission delegate before observation
            var status = await pending.ConfigureAwait(false);
            Publish(new(vm, status, false, status.IsServerCore, status.Error));
        }
        catch (Exception ex)
        {
            watching.TryRemove(vm, out _);
            WindowsInstallStatus? status = null;
            try { status = WindowsUnattendedInstallService.GetStatus(vm); }
            catch (Exception) { }
            Publish(new(vm, status, true, serverCore, status?.Error ?? ex.Message));
            return;
        }
        await WatchAsync(vm, serverCore).ConfigureAwait(false);
    }

    private static async Task WatchAsync(Guid vm, bool serverCore)
    {
        var token = shutdownCts.Token;
        try
        {
            while (!token.IsCancellationRequested && Active(Current(vm)?.Status))
            {
                await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
                var state = WindowsUnattendedInstallService.GetStatus(vm);
                Publish(new(vm, state, state == null, state?.IsServerCore ?? serverCore, state?.Error));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { Publish(new(vm, Current(vm)?.Status, true, serverCore, ex.Message)); }
        finally { watching.TryRemove(vm, out _); }
    }

    private static void Publish(Snapshot next)
    {
        if (snapshots.TryGetValue(next.VmId, out var old) && old == next) return;
        snapshots[next.VmId] = next;
        Changed?.Invoke(next);
    }
}
