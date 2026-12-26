using System.Diagnostics;
using ExHyperV.App.Diagnostics;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using ExHyperV.App.Backend;
using ExHyperV.Services;

namespace ExHyperV.App;

// Core owns power, guest observation and cleanup. The app owns one status subscription
// per VM across page navigation. Only non-secret snapshots are retained.
internal static class WindowsInstallCoordinator
{
    internal sealed record Snapshot(Guid VmId, WindowsInstallStatus? Status, bool Failed, bool ServerCore, string? Error = null);
    private sealed class InstallState(IHyperVBackend backend)
    {
        internal IHyperVBackend Backend { get; } = backend;
        internal ConcurrentDictionary<Guid, Snapshot> Snapshots { get; } = new();
        internal ConcurrentDictionary<Guid, byte> Watching { get; } = new();
    }

    private static readonly ConditionalWeakTable<IHyperVBackend, InstallState> states = new();
    private static readonly CancellationTokenSource shutdownCts = new();
    internal static event Action<Snapshot>? Changed;

    internal static void Shutdown() => shutdownCts.Cancel();

    internal static bool Active(WindowsInstallStatus? s) => s != null &&
        s.Phase is not (WindowsInstallPhase.Completed or WindowsInstallPhase.Exited);

    private static InstallState CurrentState => states.GetValue(AppBackend.Current, static backend => new(backend));

    internal static Snapshot? Current(Guid vm) => CurrentState.Snapshots.GetValueOrDefault(vm);

    internal static Task RecoverOnLaunchAsync() => Task.Run(async () =>
    {
        var token = shutdownCts.Token;
        if (token.IsCancellationRequested) return;
        try
        {
            var installs = CurrentState;
            await using var query = installs.Backend.Query.CreateScope();
            var inventory = await query.QueryAsync(new VmQueryRequest((VmQueryField[])[VmIdentityFields.Name]), token).WaitAsync(token);
            if (inventory.HasData)
                await RecoverAsync(installs, inventory.Data.VirtualMachines.Select(row => Guid.Parse(row.Key))).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException) AppDiagnostics.Failure("Installation", "RecoveryProbeFailed", ex, TraceEventType.Warning);
            // VMMS may still be starting at logon. The VM page also requests recovery on inventory refresh.
        }
    });

    internal static void Start(Guid vm, bool serverCore, Func<IVmLifecycleBackend, Task<WindowsInstallStatus>> start)
    {
        var installs = CurrentState;
        if (shutdownCts.IsCancellationRequested || !installs.Watching.TryAdd(vm, 0)) return;
        Publish(installs, new(vm, null, false, serverCore));
        _ = BeginAsync(installs, vm, start, serverCore);
    }

    internal static Task RecoverAsync(IEnumerable<Guid> machines) => RecoverAsync(CurrentState, machines);

    private static Task RecoverAsync(InstallState installs, IEnumerable<Guid> machines)
    {
        var ids = machines.ToArray();
        var token = shutdownCts.Token;
        if (token.IsCancellationRequested) return Task.CompletedTask;
        return Task.Run(() =>
        {
            foreach (var vm in ids)
            {
                if (token.IsCancellationRequested) break;
                if (installs.Watching.ContainsKey(vm)) continue;
                WindowsInstallStatus? state;
                try { state = installs.Backend.Lifecycle.GetInstallStatus(vm); }
                catch (Exception ex) { Publish(installs, new(vm, null, true, false, ex.Message)); continue; }
                if (!Active(state) || !installs.Watching.TryAdd(vm, 0)) continue;
                Publish(installs, new(vm, state, false, state!.IsServerCore, state.Error));
                _ = BeginAsync(installs, vm, lifecycle => lifecycle.RecoverInstallAsync(vm), state.IsServerCore);
            }
        });
    }

    internal static async Task DismissFailedAsync(Guid vm)
    {
        var installs = CurrentState;
        var lifecycle = installs.Backend.Lifecycle;
        installs.Watching.TryRemove(vm, out _);
        try
        {
            if (lifecycle.GetInstallStatus(vm) != null)
                await lifecycle.ExitInstallAsync(vm).WaitAsync(shutdownCts.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 用户已决定退出并自行处理，清理失败不应阻断返回虚拟机列表。
        }
        installs.Snapshots.TryRemove(vm, out _);
    }

    internal static async Task RetryAsync(Guid vm)
    {
        if (shutdownCts.IsCancellationRequested) return;
        var installs = CurrentState;
        try
        {
            var status = await installs.Backend.Lifecycle.RetryInstallCleanupAsync(vm).WaitAsync(shutdownCts.Token).ConfigureAwait(false);
            Publish(installs, new(vm, status, false, status.IsServerCore, status.Error));
            if (Active(status) && !shutdownCts.IsCancellationRequested && installs.Watching.TryAdd(vm, 0))
                _ = WatchAsync(installs, vm, status.IsServerCore);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var current = installs.Snapshots.GetValueOrDefault(vm);
            Publish(installs, new(vm, current?.Status, true, current?.ServerCore ?? false, ex.Message));
        }
    }

    private static async Task BeginAsync(InstallState installs, Guid vm,
        Func<IVmLifecycleBackend, Task<WindowsInstallStatus>>? begin, bool serverCore)
    {
        try
        {
            var pending = begin!(installs.Backend.Lifecycle);
            begin = null; // release the credential-bearing submission delegate before observation
            var status = await pending.ConfigureAwait(false);
            Publish(installs, new(vm, status, false, status.IsServerCore, status.Error));
        }
        catch (Exception ex)
        {
            installs.Watching.TryRemove(vm, out _);
            WindowsInstallStatus? status = null;
            try { status = installs.Backend.Lifecycle.GetInstallStatus(vm); }
            catch (Exception statusError) { AppDiagnostics.Failure("Installation", "StatusReadFailed", statusError, TraceEventType.Warning); }
            Publish(installs, new(vm, status, true, serverCore, status?.Error ?? ex.Message));
            return;
        }
        await WatchAsync(installs, vm, serverCore).ConfigureAwait(false);
    }

    private static async Task WatchAsync(InstallState installs, Guid vm, bool serverCore)
    {
        var token = shutdownCts.Token;
        try
        {
            while (!token.IsCancellationRequested && Active(installs.Snapshots.GetValueOrDefault(vm)?.Status))
            {
                await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
                var state = installs.Backend.Lifecycle.GetInstallStatus(vm);
                Publish(installs, new(vm, state, state == null, state?.IsServerCore ?? serverCore, state?.Error));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { Publish(installs, new(vm, installs.Snapshots.GetValueOrDefault(vm)?.Status, true, serverCore, ex.Message)); }
        finally { installs.Watching.TryRemove(vm, out _); }
    }

    private static void Publish(InstallState installs, Snapshot next)
    {
        if (installs.Snapshots.TryGetValue(next.VmId, out var old) && old == next) return;
        installs.Snapshots[next.VmId] = next;
        if (ReferenceEquals(installs.Backend, AppBackend.Current)) Changed?.Invoke(next);
    }
}
