using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ExHyperV.App.UI.Shell;

internal readonly record struct SingleInstanceAcquisition(SingleInstanceCoordinator? Coordinator, bool SignaledExisting);

/// <summary>
/// Coordinates per-session single-instance ownership and cross-process window activation.
/// </summary>
internal sealed partial class SingleInstanceCoordinator : IDisposable
{
    internal const string DefaultMutexName = @"Local\ExHyperV.App.SingleInstance";
    internal const string DefaultWakeEventName = @"Local\ExHyperV.App.SingleInstance.Activate";
    private const uint AsfwAny = unchecked((uint)-1);
    private const int SwShow = 5;
    private const int SwRestore = 9;
    private static readonly TimeSpan DefaultHandoffTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RetrySlice = TimeSpan.FromMilliseconds(25);

    private readonly Mutex mutex;
    private readonly EventWaitHandle wakeEvent;
    private readonly ManualResetEventSlim stopEvent = new(false);
    private readonly int owningThreadId;
    private readonly object gate = new();
    private Thread? listenerThread;
    private int disposed;

    private SingleInstanceCoordinator(Mutex mutex, EventWaitHandle wakeEvent, int owningThreadId)
    {
        this.mutex = mutex;
        this.wakeEvent = wakeEvent;
        this.owningThreadId = owningThreadId;
    }

    internal static SingleInstanceAcquisition TryAcquire(bool activateExisting) =>
        TryAcquire(DefaultMutexName, DefaultWakeEventName, activateExisting, DefaultHandoffTimeout, GrantAnyForeground);

    internal static SingleInstanceAcquisition TryAcquire(
        string mutexName,
        string wakeEventName,
        bool activateExisting,
        TimeSpan handoffTimeout,
        Action? beforeSignal = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mutexName);
        ArgumentException.ThrowIfNullOrWhiteSpace(wakeEventName);

        Mutex? mutex;
        try
        {
            mutex = new Mutex(initiallyOwned: false, mutexName);
        }
        catch (UnauthorizedAccessException)
        {
            bool signaled = activateExisting && TrySignalExisting(wakeEventName, beforeSignal) == SignalOutcome.Signaled;
            return new(null, signaled);
        }

        bool owned = false;
        try
        {
            owned = TryWaitMutex(mutex, 0);
            if (!owned)
            {
                if (!activateExisting)
                    return new(null, false);

                long deadline = Stopwatch.GetTimestamp() +
                    (long)(Math.Max(0, handoffTimeout.TotalSeconds) * Stopwatch.Frequency);
                while (true)
                {
                    var signal = TrySignalExisting(wakeEventName, beforeSignal);
                    if (signal == SignalOutcome.Signaled)
                        return new(null, true);
                    if (signal == SignalOutcome.AccessDenied)
                        return new(null, false);

                    long remainingTicks = deadline - Stopwatch.GetTimestamp();
                    if (remainingTicks <= 0)
                        return new(null, false);

                    int waitMs = (int)Math.Clamp(
                        Math.Ceiling(remainingTicks * 1000.0 / Stopwatch.Frequency),
                        1,
                        (int)RetrySlice.TotalMilliseconds);
                    if (TryWaitMutex(mutex, waitMs))
                    {
                        owned = true;
                        break;
                    }
                }
            }

            var wakeEvent = new EventWaitHandle(initialState: false, EventResetMode.AutoReset, wakeEventName);
            var coordinator = new SingleInstanceCoordinator(mutex, wakeEvent, Environment.CurrentManagedThreadId);
            mutex = null!;
            return new(coordinator, false);
        }
        finally
        {
            if (mutex != null)
            {
                if (owned)
                {
                    try { mutex.ReleaseMutex(); }
                    catch (ApplicationException) { }
                    catch (ObjectDisposedException) { }
                }
                mutex.Dispose();
            }
        }
    }

    internal void StartListening(Action onActivate, Action<Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(onActivate);
        lock (gate)
        {
            if (Volatile.Read(ref disposed) != 0 || listenerThread != null) return;
            var thread = new Thread(() => ListenLoop(onActivate, onError))
            {
                IsBackground = true,
                Name = "ExHyperV single-instance listener"
            };
            listenerThread = thread;
            thread.Start();
        }
    }

    private void ListenLoop(Action onActivate, Action<Exception>? onError)
    {
        WaitHandle[] handles = [wakeEvent, stopEvent.WaitHandle];
        while (Volatile.Read(ref disposed) == 0)
        {
            int signaled;
            try
            {
                signaled = WaitHandle.WaitAny(handles);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            if (signaled != 0 || Volatile.Read(ref disposed) != 0)
                return;
            try
            {
                onActivate();
            }
            catch (Exception error)
            {
                onError?.Invoke(error);
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;

        Thread? thread;
        lock (gate)
        {
            thread = listenerThread;
            listenerThread = null;
        }

        stopEvent.Set();
        if (thread != null && thread != Thread.CurrentThread)
            thread.Join(TimeSpan.FromMilliseconds(500));

        wakeEvent.Dispose();
        stopEvent.Dispose();

        if (Environment.CurrentManagedThreadId == owningThreadId)
        {
            try { mutex.ReleaseMutex(); }
            catch (ApplicationException) { }
            catch (ObjectDisposedException) { }
        }
        mutex.Dispose();
    }

    internal static void BringWindowToFront(nint hwnd)
    {
        if (hwnd == 0) return;
        if (IsIconic(hwnd) != 0)
            ShowWindow(hwnd, SwRestore);
        else if (IsWindowVisible(hwnd) == 0)
            ShowWindow(hwnd, SwShow);
        SetForegroundWindow(hwnd);
    }

    private static bool TryWaitMutex(Mutex mutex, int timeoutMs)
    {
        try
        {
            return mutex.WaitOne(timeoutMs);
        }
        catch (AbandonedMutexException)
        {
            // Per Win32/CLR contract, the calling thread now owns the abandoned mutex.
            return true;
        }
    }

    private enum SignalOutcome { NotFound, Signaled, AccessDenied }

    private static SignalOutcome TrySignalExisting(string wakeEventName, Action? beforeSignal)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(wakeEventName, out var existing))
                return SignalOutcome.NotFound;
            using (existing)
            {
                try { beforeSignal?.Invoke(); }
                catch (Exception) { }
                existing.Set();
                return SignalOutcome.Signaled;
            }
        }
        catch (UnauthorizedAccessException)
        {
            return SignalOutcome.AccessDenied;
        }
    }

    private static void GrantAnyForeground() => AllowSetForegroundWindow(AsfwAny);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial int AllowSetForegroundWindow(uint processId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial int IsIconic(nint hwnd);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial int IsWindowVisible(nint hwnd);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial int ShowWindow(nint hwnd, int command);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial int SetForegroundWindow(nint hwnd);
}
