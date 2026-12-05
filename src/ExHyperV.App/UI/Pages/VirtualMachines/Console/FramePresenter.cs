using ExHyperV.App.UI.Shared.ConsoleHost;
using ExHyperV.ConsoleIpc;
using ExHyperV.Services;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal enum ConsoleGpuPresentResult { Presented, TransientFailure, PermanentFailure }

internal sealed class FramePresenter : IDisposable
{
    private readonly Func<Action, bool> enqueue;
    private readonly Action<ConsoleFrame, ConsoleFrameDamage> present;
    private readonly Func<ConsoleGpuFrame, ConsoleGpuPresentResult> presentGpu;
    private readonly Action cpuRequested;
    private readonly IConsoleGpuSource? source;
    private readonly bool allowGpuRecovery;
    private readonly int[] recoveryDelaysMs;
    private readonly int steadyDelayMs;
    private readonly Func<int, Action, IDisposable> scheduleRetry;
    private readonly ConsoleDamageAccumulator damage = new();
    private readonly object gate = new();
    private IConsoleGpuDelivery? delivery;
    private ConsoleFrame? latest;
    private bool gpuPending, scheduled, disposed, started, showingGpu, cpuActive, gpuDisabled;
    private bool gpuWakePending;
    private int recoveryAttempt;
    private ulong recoveryGeneration;
    private IDisposable? recoveryTimer;

    internal FramePresenter(Func<Action, bool> enqueue, Action<ConsoleFrame, ConsoleFrameDamage> present,
        IConsoleGpuSource? source, Func<ConsoleGpuFrame, bool> presentGpu, Action cpuRequested,
        bool allowGpuRecovery = false, int[]? gpuRecoveryDelaysMs = null,
        Func<int, Action, IDisposable>? scheduleRetry = null, int? steadyGpuRecoveryDelayMs = null)
        : this(enqueue, present, source, frame => presentGpu(frame) ? ConsoleGpuPresentResult.Presented : ConsoleGpuPresentResult.PermanentFailure,
            cpuRequested, allowGpuRecovery, gpuRecoveryDelaysMs, scheduleRetry, steadyGpuRecoveryDelayMs) { }

    internal FramePresenter(Func<Action, bool> enqueue, Action<ConsoleFrame, ConsoleFrameDamage> present,
        IConsoleGpuSource? source, Func<ConsoleGpuFrame, ConsoleGpuPresentResult> presentGpu, Action cpuRequested,
        bool allowGpuRecovery = false, int[]? gpuRecoveryDelaysMs = null,
        Func<int, Action, IDisposable>? scheduleRetry = null, int? steadyGpuRecoveryDelayMs = null)
    {
        this.enqueue = enqueue;
        this.present = present;
        this.presentGpu = presentGpu;
        this.cpuRequested = cpuRequested;
        this.source = source;
        this.allowGpuRecovery = allowGpuRecovery;
        recoveryDelaysMs = gpuRecoveryDelaysMs ?? [500, 1000, 2000, 4000];
        steadyDelayMs = steadyGpuRecoveryDelayMs ?? (gpuRecoveryDelaysMs == null ? 5000 : 0);
        this.scheduleRetry = scheduleRetry ?? ((delayMs, callback) =>
            new System.Threading.Timer(static s => ((Action)s!).Invoke(), callback, delayMs, Timeout.Infinite));
        try { delivery = source?.OpenDelivery(); }
        catch (Exception) { cpuActive = true; cpuRequested(); }
        if (delivery != null)
        {
            delivery.Available += Available;
            Available();
        }
    }

    internal void Start()
    {
        ulong gen = 0;
        lock (gate)
        {
            started = true;
            if (gpuWakePending && !disposed && !gpuDisabled && delivery == null)
            {
                gpuWakePending = false;
                gen = ++recoveryGeneration;
            }
            if (latest != null || gpuPending) Schedule();
        }
        if (gen != 0) enqueue(() => TryReopenGpu(gen));
    }

    internal void NotifyGpuAvailable()
    {
        IDisposable? oldTimer;
        ulong gen = 0;
        lock (gate)
        {
            if (disposed || gpuDisabled || !allowGpuRecovery || delivery != null || source == null) return;
            oldTimer = recoveryTimer;
            recoveryTimer = null;
            recoveryAttempt = 0;
            if (started) gen = ++recoveryGeneration;
            else gpuWakePending = true;
        }
        oldTimer?.Dispose();
        if (gen != 0) enqueue(() => TryReopenGpu(gen));
    }

    internal void Receive(ConsoleFrame frame)
    {
        lock (gate)
        {
            if (disposed || showingGpu) return;
            damage.Add(frame);
            latest?.Dispose();
            latest = frame.Retain();
            Schedule();
        }
    }

    private void Available()
    {
        lock (gate)
        {
            if (disposed || delivery == null) return;
            gpuPending = true;
            Schedule();
        }
    }

    private void Schedule()
    {
        if (!started || scheduled) return;
        scheduled = enqueue(PresentLatest);
        if (!scheduled) { latest?.Dispose(); latest = null; }
    }

    private void PresentLatest()
    {
        ConsoleFrame? frame;
        ConsoleFrameDamage? update;
        IConsoleGpuDelivery? gpu;
        lock (gate)
        {
            if (disposed) return;
            frame = latest;
            latest = null;
            update = frame == null ? null : damage.Take();
            gpu = gpuPending ? delivery : null;
            scheduled = gpuPending = false;
        }
        using (frame)
        {
            if (gpu != null)
            {
                bool takingLatest = true;
                bool? permanentFailure = null;
                try
                {
                    using var shared = gpu.TakeLatest();
                    takingLatest = false;
                    var result = shared == null ? (ConsoleGpuPresentResult?)null : presentGpu(shared);
                    if (result == ConsoleGpuPresentResult.Presented)
                    {
                        lock (gate)
                        {
                            if (delivery == gpu)
                            {
                                if (latest != null)
                                {
                                    latest.Dispose();
                                    latest = null;
                                    damage.Take();
                                }
                                showingGpu = true;
                                cpuActive = false;
                                recoveryAttempt = 0;
                            }
                        }
                        return;
                    }
                    if (result.HasValue) permanentFailure = result != ConsoleGpuPresentResult.TransientFailure || !allowGpuRecovery;
                }
                catch (IOException) when (takingLatest) { permanentFailure = !allowGpuRecovery; }
                catch (Exception) { permanentFailure = true; }
                if (permanentFailure.HasValue) HandleGpuFailure(gpu, permanentFailure.Value);
            }
            lock (gate) { if (showingGpu) return; }
            if (frame != null) present(frame, update!);
        }
    }

    internal void NotifyGpuTransientFailure()
    {
        IConsoleGpuDelivery? gpu;
        lock (gate) gpu = delivery;
        if (gpu != null) HandleGpuFailure(gpu, permanent: !allowGpuRecovery);
    }

    private void HandleGpuFailure(IConsoleGpuDelivery gpu, bool permanent)
    {
        bool wasCpuActive;
        ulong gen;
        IDisposable? oldTimer = null;
        lock (gate)
        {
            if (delivery != gpu) return;
            delivery = null;
            gpuPending = showingGpu = false;
            wasCpuActive = cpuActive;
            gen = recoveryGeneration;
            if (permanent)
            {
                gpuDisabled = true;
                recoveryGeneration++;
                oldTimer = recoveryTimer;
                recoveryTimer = null;
            }
        }
        oldTimer?.Dispose();
        bool switched = SwitchToCpu(gpu);
        if (permanent || (switched && !wasCpuActive)) cpuRequested();
        if (!permanent) ScheduleGpuRecovery(gen);
    }

    private bool SwitchToCpu(IConsoleGpuDelivery gpu)
    {
        gpu.Available -= Available;
        try { gpu.RequestCpu(); }
        catch (Exception) { return false; } // The source may have closed or forbidden CPU fallback.
        finally { gpu.Dispose(); }
        lock (gate) cpuActive = true;
        return true;
    }

    private void ScheduleGpuRecovery(ulong expectedGeneration)
    {
        int delayMs;
        ulong gen;
        IDisposable? oldTimer;
        lock (gate)
        {
            if (disposed || gpuDisabled || delivery != null || source == null ||
                recoveryGeneration != expectedGeneration) return;
            if (recoveryAttempt < recoveryDelaysMs.Length) delayMs = recoveryDelaysMs[recoveryAttempt++];
            else if (steadyDelayMs > 0) delayMs = steadyDelayMs;
            else return;
            gen = ++recoveryGeneration;
            oldTimer = recoveryTimer;
            recoveryTimer = null;
        }
        oldTimer?.Dispose();
        var timer = scheduleRetry(delayMs, () => OnRecoveryTimer(gen));
        lock (gate)
        {
            if (!disposed && !gpuDisabled && recoveryGeneration == gen && delivery == null)
            {
                recoveryTimer = timer;
                return;
            }
        }
        timer.Dispose();
    }

    private void OnRecoveryTimer(ulong gen)
    {
        lock (gate) { if (disposed || gpuDisabled || recoveryGeneration != gen) return; }
        enqueue(() => TryReopenGpu(gen));
    }

    private void TryReopenGpu(ulong gen)
    {
        IDisposable? doneTimer;
        bool canReopen;
        lock (gate)
        {
            if (recoveryGeneration != gen) return;
            doneTimer = recoveryTimer;
            recoveryTimer = null;
            canReopen = !disposed && !gpuDisabled && started && delivery == null;
        }
        doneTimer?.Dispose();
        if (!canReopen || source == null) return;

        IConsoleGpuDelivery reopened;
        try { reopened = source.OpenDelivery(); }
        catch (ObjectDisposedException) { return; }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            ScheduleGpuRecovery(gen);
            return;
        }
        catch (Exception) { return; }
        reopened.Available += Available;
        bool attached;
        lock (gate)
        {
            attached = !disposed && !gpuDisabled && delivery == null && recoveryGeneration == gen;
            if (attached)
            {
                delivery = reopened;
                gpuPending = true;
            }
        }
        if (!attached)
        {
            reopened.Available -= Available;
            reopened.Dispose();
            return;
        }
        Available();
    }

    internal void RequestCpu()
    {
        IDisposable? oldTimer;
        IConsoleGpuDelivery? gpu;
        lock (gate)
        {
            gpuDisabled = true;
            recoveryGeneration++;
            oldTimer = recoveryTimer;
            recoveryTimer = null;
            gpu = delivery;
            delivery = null;
            if (gpu != null) gpuPending = showingGpu = false;
        }
        oldTimer?.Dispose();
        if (gpu == null) return;
        SwitchToCpu(gpu);
        cpuRequested();
    }

    public void Dispose()
    {
        IDisposable? oldTimer;
        IConsoleGpuDelivery? gpu;
        lock (gate)
        {
            disposed = true;
            recoveryGeneration++;
            oldTimer = recoveryTimer;
            recoveryTimer = null;
            gpu = delivery;
            delivery = null;
            latest?.Dispose();
            latest = null;
        }
        oldTimer?.Dispose();
        if (gpu != null) { gpu.Available -= Available; gpu.Dispose(); }
    }
}
