using ExHyperV.App.UI.Shared.ConsoleHost;
using ExHyperV.ConsoleIpc;
using ExHyperV.Services;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal sealed class FramePresenter : IDisposable
{
    private readonly Func<Action, bool> enqueue;
    private readonly Action<ConsoleFrame, ConsoleFrameDamage> present;
    private readonly Func<ConsoleGpuFrame, bool> presentGpu;
    private readonly Action cpuRequested;
    private readonly IConsoleGpuSource? source;
    private readonly bool allowGpuRecovery;
    private readonly int[] recoveryDelaysMs;
    private readonly Func<int, Action, IDisposable> scheduleRetry;
    private readonly ConsoleDamageAccumulator damage = new();
    private readonly object gate = new();
    private IConsoleGpuDelivery? delivery;
    private ConsoleFrame? latest;
    private bool gpuPending, scheduled, disposed, started, showingGpu, cpuActive, gpuDisabled;
    private int recoveryAttempt;
    private ulong recoveryGeneration;
    private IDisposable? recoveryTimer;

    internal FramePresenter(Func<Action, bool> enqueue, Action<ConsoleFrame, ConsoleFrameDamage> present,
        IConsoleGpuSource? source, Func<ConsoleGpuFrame, bool> presentGpu, Action cpuRequested,
        bool allowGpuRecovery = false, int[]? gpuRecoveryDelaysMs = null,
        Func<int, Action, IDisposable>? scheduleRetry = null)
    {
        this.enqueue = enqueue;
        this.present = present;
        this.presentGpu = presentGpu;
        this.cpuRequested = cpuRequested;
        this.source = source;
        this.allowGpuRecovery = allowGpuRecovery;
        recoveryDelaysMs = gpuRecoveryDelaysMs ?? [1500, 3000, 6000];
        this.scheduleRetry = scheduleRetry ?? ((delayMs, callback) =>
            new System.Threading.Timer(static s => ((Action)s!).Invoke(), callback, delayMs, Timeout.Infinite));
        try { delivery = source?.OpenDelivery(); }
        catch (Exception) { cpuRequested(); }
        if (delivery != null)
        {
            delivery.Available += Available;
            Available();
        }
    }

    internal void Start()
    {
        lock (gate)
        {
            started = true;
            if (latest != null || gpuPending) Schedule();
        }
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
                    if (shared != null && presentGpu(shared))
                    {
                        lock (gate)
                        {
                            if (delivery == gpu)
                            {
                                showingGpu = true;
                                cpuActive = false;
                                recoveryAttempt = 0;
                            }
                        }
                        return;
                    }
                    if (shared != null) permanentFailure = true;
                }
                catch (IOException) when (takingLatest) { permanentFailure = !allowGpuRecovery; }
                catch (Exception) { permanentFailure = true; }
                if (permanentFailure.HasValue) HandleGpuFailure(gpu, permanentFailure.Value);
            }
            lock (gate) { if (showingGpu) return; }
            if (frame != null) present(frame, update!);
        }
    }

    private void HandleGpuFailure(IConsoleGpuDelivery gpu, bool permanent)
    {
        bool wasCpuActive;
        IDisposable? oldTimer = null;
        lock (gate)
        {
            if (delivery != gpu) return;
            delivery = null;
            gpuPending = showingGpu = false;
            wasCpuActive = cpuActive;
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
        if (!permanent) ScheduleGpuRecovery();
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

    private void ScheduleGpuRecovery()
    {
        int delayMs;
        ulong gen;
        IDisposable? oldTimer;
        lock (gate)
        {
            if (disposed || gpuDisabled || delivery != null || source == null ||
                recoveryAttempt >= recoveryDelaysMs.Length) return;
            delayMs = recoveryDelaysMs[recoveryAttempt++];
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
