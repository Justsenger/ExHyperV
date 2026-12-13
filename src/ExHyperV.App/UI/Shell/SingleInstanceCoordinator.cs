using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace ExHyperV.App.UI.Shell;

internal readonly record struct SingleInstanceAcquisition(SingleInstanceCoordinator? Coordinator, bool SignaledExisting);

/// <summary>
/// Coordinates per-session single-instance ownership and cross-process window activation.
/// </summary>
internal sealed partial class SingleInstanceCoordinator : IDisposable
{
    internal const string DefaultMutexName = @"Local\ExHyperV.App.SingleInstance";
    internal const string DefaultWakeEventName = @"Local\ExHyperV.App.SingleInstance.Activate";
    internal static string DefaultCommandPipeName => $"ExHyperV.App.SingleInstance.Command.{Process.GetCurrentProcess().SessionId}";
    private const int MaxCommandBytes = 4096;
    private const uint AsfwAny = unchecked((uint)-1);
    private const int SwShow = 5;
    private const int SwRestore = 9;
    private static readonly TimeSpan DefaultHandoffTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RetrySlice = TimeSpan.FromMilliseconds(25);

    private readonly Mutex mutex;
    private readonly EventWaitHandle wakeEvent;
    private readonly ManualResetEventSlim stopEvent = new(false);
    private readonly CancellationTokenSource pipeCts = new();
    private readonly int owningThreadId;
    private readonly object gate = new();
    private Thread? listenerThread;
    private Task? commandListenerTask;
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

    internal void StartCommandListening(Action<string> onCommand, Action<Exception>? onError = null, string? pipeName = null)
    {
        ArgumentNullException.ThrowIfNull(onCommand);
        string targetPipe = string.IsNullOrWhiteSpace(pipeName) ? DefaultCommandPipeName : pipeName;
        lock (gate)
        {
            if (Volatile.Read(ref disposed) != 0 || commandListenerTask != null) return;
            commandListenerTask = Task.Run(() => CommandListenLoopAsync(targetPipe, onCommand, onError, pipeCts.Token));
        }
    }

    internal static bool TrySendCommand(string commandLine, TimeSpan? timeout = null, string? pipeName = null)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return false;
        string targetPipe = string.IsNullOrWhiteSpace(pipeName) ? DefaultCommandPipeName : pipeName;
        byte[] payload = Encoding.UTF8.GetBytes(commandLine.Replace('\r', ' ').Replace('\n', ' ') + "\n");
        if (payload.Length > MaxCommandBytes) return false;

        GrantAnyForeground();
        TimeSpan budget = timeout ?? TimeSpan.FromSeconds(2);
        long deadline = Stopwatch.GetTimestamp() + (long)(Math.Max(0.1, budget.TotalSeconds) * Stopwatch.Frequency);
        while (true)
        {
            long remainingMs = (long)Math.Ceiling((deadline - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency);
            if (remainingMs <= 0) return false;
            try
            {
                using var client = new NamedPipeClientStream(".", targetPipe, PipeDirection.Out, PipeOptions.CurrentUserOnly);
                client.Connect((int)Math.Clamp(remainingMs, 50, 500));
                client.Write(payload, 0, payload.Length);
                client.Flush();
                return true;
            }
            catch (TimeoutException)
            {
                if (Stopwatch.GetTimestamp() >= deadline) return false;
            }
            catch (IOException)
            {
                if (Stopwatch.GetTimestamp() >= deadline) return false;
                Thread.Sleep(25);
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    private async Task CommandListenLoopAsync(string pipeName, Action<string> onCommand, Action<Exception>? onError, CancellationToken token)
    {
        while (!token.IsCancellationRequested && Volatile.Read(ref disposed) == 0)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    pipeName,
                    PipeDirection.In,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                string? line = await ReadSingleCommandLineAsync(server, token).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(line))
                {
                    try { onCommand(line); }
                    catch (Exception error) { onError?.Invoke(error); }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                onError?.Invoke(error);
                try { await Task.Delay(100, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    private static async Task<string?> ReadSingleCommandLineAsync(Stream stream, CancellationToken token)
    {
        byte[] buffer = new byte[MaxCommandBytes];
        int total = 0;
        while (total < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), token).ConfigureAwait(false);
            if (read <= 0) break;
            int newline = Array.IndexOf(buffer, (byte)'\n', total, read);
            if (newline >= 0)
            {
                total = newline;
                break;
            }
            total += read;
        }
        if (total == 0) return null;
        return Encoding.UTF8.GetString(buffer, 0, total).Trim();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;

        Thread? thread;
        Task? pipeTask;
        lock (gate)
        {
            thread = listenerThread;
            listenerThread = null;
            pipeTask = commandListenerTask;
            commandListenerTask = null;
        }

        stopEvent.Set();
        try { pipeCts.Cancel(); } catch (ObjectDisposedException) { }
        if (thread != null && thread != Thread.CurrentThread)
            thread.Join(TimeSpan.FromMilliseconds(500));
        if (pipeTask != null)
        {
            try { pipeTask.Wait(TimeSpan.FromMilliseconds(300)); } catch { }
        }

        pipeCts.Dispose();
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
