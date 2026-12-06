using ExHyperV.App.UI.Shared.ConsoleHost;
using ExHyperV.ConsoleIpc;
using ExHyperV.Services;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal enum ConsoleGpuPresentResult { Presented, TransientFailure, UnresolvedReadTimeout, PermanentFailure }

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
    private bool gpuReadStalled, switchingToCpu;
    private readonly Func<long> clockMs;
    private long earliestRetryAtMs, firstGpuSuccessAtMs;
    private int consecutiveGpuSuccesses, recoveryAttempt;
    private ulong recoveryGeneration;
    private IDisposable? recoveryTimer;

    internal FramePresenter(Func<Action, bool> enqueue, Action<ConsoleFrame, ConsoleFrameDamage> present,
        IConsoleGpuSource? source, Func<ConsoleGpuFrame, bool> presentGpu, Action cpuRequested,
        bool allowGpuRecovery = false, int[]? gpuRecoveryDelaysMs = null,
        Func<int, Action, IDisposable>? scheduleRetry = null, int? steadyGpuRecoveryDelayMs = null, Func<long>? clockMs = null)
        : this(enqueue, present, source, frame => presentGpu(frame) ? ConsoleGpuPresentResult.Presented : ConsoleGpuPresentResult.PermanentFailure,
            cpuRequested, allowGpuRecovery, gpuRecoveryDelaysMs, scheduleRetry, steadyGpuRecoveryDelayMs, clockMs) { }

    internal FramePresenter(Func<Action, bool> enqueue, Action<ConsoleFrame, ConsoleFrameDamage> present,
        IConsoleGpuSource? source, Func<ConsoleGpuFrame, ConsoleGpuPresentResult> presentGpu, Action cpuRequested,
        bool allowGpuRecovery = false, int[]? gpuRecoveryDelaysMs = null,
        Func<int, Action, IDisposable>? scheduleRetry = null, int? steadyGpuRecoveryDelayMs = null, Func<long>? clockMs = null)
    {
        this.clockMs = clockMs ?? (() => Environment.TickCount64);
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
        lock (gate)
        {
            started = true;
            if (latest != null || gpuPending) Schedule();
            if (!gpuWakePending) return;
        }
        NotifyGpuAvailable();
    }

    internal void NotifyStalledReadCompleted()
    {
        lock (gate)
        {
            if (!gpuReadStalled) return;
            gpuReadStalled = false;
        }
        NotifyGpuAvailable();
    }

    internal void NotifyGpuAvailable()
    {
        ulong gen;
        lock (gate)
        {
            if (disposed || gpuDisabled || gpuReadStalled || !allowGpuRecovery || delivery != null || source == null) return;
            gpuWakePending = true;
            if (!started || switchingToCpu) return;
            long remaining = earliestRetryAtMs - clockMs();
            if (remaining > 0)
            {
                if (recoveryTimer == null) ArmTimer((int)remaining);
                return;
            }
            gpuWakePending = false;
            recoveryTimer?.Dispose();
            recoveryTimer = null;
            gen = ++recoveryGeneration;
        }
        enqueue(() => TryReopenGpu(gen));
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
                ConsoleGpuPresentResult? failure = null;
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
                                long now = clockMs();
                                if (consecutiveGpuSuccesses == 0) firstGpuSuccessAtMs = now;
                                if (consecutiveGpuSuccesses < 10) consecutiveGpuSuccesses++;
                                if (consecutiveGpuSuccesses >= 10 || now - firstGpuSuccessAtMs >= 2000)
                                    recoveryAttempt = 0;
                            }
                        }
                        return;
                    }
                    failure = result;
                }
                catch (IOException) when (takingLatest) { failure = ConsoleGpuPresentResult.TransientFailure; }
                catch (Exception) { failure = ConsoleGpuPresentResult.PermanentFailure; }
                if (failure.HasValue && HandleGpuFailure(gpu, failure.Value, transport: takingLatest))
                    return;
            }
            lock (gate) { if (showingGpu) return; }
            if (frame != null) present(frame, update!);
        }
    }

    internal void NotifyGpuTransientFailure()
    {
        IConsoleGpuDelivery? gpu;
        lock (gate) gpu = delivery;
        if (gpu != null) HandleGpuFailure(gpu, ConsoleGpuPresentResult.TransientFailure);
    }

    private bool HandleGpuFailure(IConsoleGpuDelivery gpu, ConsoleGpuPresentResult result, bool transport = false)
    {
        bool wasCpuActive;
        bool wasShowingGpu;
        int delay = -1;
        lock (gate)
        {
            if (delivery != gpu) return false;
            delivery = null;
            wasShowingGpu = showingGpu;
            gpuPending = showingGpu = gpuWakePending = false;
            if (wasShowingGpu && latest != null)
            {
                latest.Dispose();
                latest = null;
                damage.Take();
            }
            wasCpuActive = cpuActive;
            consecutiveGpuSuccesses = 0;
            gpuReadStalled = result == ConsoleGpuPresentResult.UnresolvedReadTimeout;
            gpuDisabled = !allowGpuRecovery || result == ConsoleGpuPresentResult.PermanentFailure;
            switchingToCpu = true;
            if (!gpuDisabled && !gpuReadStalled)
                delay = NextRetryDelay(transport);
        }
        bool switched = SwitchToCpu(gpu);
        if (result != ConsoleGpuPresentResult.TransientFailure || !allowGpuRecovery || (switched && !wasCpuActive)) cpuRequested();
        lock (gate)
        {
            switchingToCpu = false;
            if (disposed || gpuDisabled || gpuReadStalled) return wasShowingGpu;
            if (!gpuWakePending && delay >= 0) ArmTimer(delay);
            if (!gpuWakePending) return wasShowingGpu;
        }
        NotifyGpuAvailable();
        return wasShowingGpu;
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

    // Called under gate. A clean transport switch can be superseded by the server's ready notification.
    private int NextRetryDelay(bool transport)
    {
        bool fastWake = transport && recoveryAttempt == 0;
        int delay;
        if (recoveryAttempt < recoveryDelaysMs.Length) delay = recoveryDelaysMs[recoveryAttempt++];
        else if (steadyDelayMs > 0) delay = steadyDelayMs;
        else return -1;
        earliestRetryAtMs = clockMs() + (fastWake ? 0 : delay);
        return delay;
    }

    private void ArmTimer(int delay)
    {
        ulong gen = ++recoveryGeneration;
        recoveryTimer?.Dispose();
        recoveryTimer = scheduleRetry(delay, () => OnRecoveryTimer(gen));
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
            if (recoveryGeneration != gen || gpuReadStalled) return;
            long remaining = earliestRetryAtMs - clockMs();
            if (remaining > 0) { ArmTimer((int)remaining); return; }
            gpuWakePending = false;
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
            lock (gate)
            {
                if (disposed || gpuDisabled || recoveryGeneration != gen) return;
                int delay = NextRetryDelay(false);
                if (delay >= 0) ArmTimer(delay);
            }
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
