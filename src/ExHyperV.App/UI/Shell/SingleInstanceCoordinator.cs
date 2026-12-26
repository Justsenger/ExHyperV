using ExHyperV.App.Diagnostics;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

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
    private const uint PipeAccessInbound = 0x00000001;
    private const uint FileFlagFirstPipeInstance = 0x00080000;
    private const uint FileFlagOverlapped = 0x40000000;
    private const uint PipeTypeByte = 0x00000000;
    private const uint PipeReadModeByte = 0x00000000;
    private const uint PipeWait = 0x00000000;
    private const uint PipeRejectRemoteClients = 0x00000008;
    private const uint MutexAllAccess = 0x001F0001;
    private const uint EventAllAccess = 0x001F0003;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const int TokenElevationClass = 20;
    private static readonly TimeSpan DefaultHandoffTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan DefaultCommandReadTimeout = TimeSpan.FromSeconds(2);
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
            mutex = CreateHardenedMutex(mutexName);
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

            var wakeEvent = CreateHardenedWakeEvent(wakeEventName);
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

    internal void StartCommandListening(
        Action<string> onCommand,
        Action<Exception>? onError = null,
        string? pipeName = null,
        TimeSpan? readTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(onCommand);
        string targetPipe = string.IsNullOrWhiteSpace(pipeName) ? DefaultCommandPipeName : pipeName;
        TimeSpan effectiveTimeout = readTimeout ?? DefaultCommandReadTimeout;
        lock (gate)
        {
            if (Volatile.Read(ref disposed) != 0 || commandListenerTask != null) return;
            commandListenerTask = Task.Run(() => CommandListenLoopAsync(targetPipe, onCommand, onError, effectiveTimeout, pipeCts.Token));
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

    private async Task CommandListenLoopAsync(
        string pipeName,
        Action<string> onCommand,
        Action<Exception>? onError,
        TimeSpan readTimeout,
        CancellationToken token)
    {
        bool requireElevated = IsCurrentProcessElevated();
        while (!token.IsCancellationRequested && Volatile.Read(ref disposed) == 0)
        {
            try
            {
                using var server = CreateHardenedPipeServer(pipeName, requireElevated);
                await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                if (!VerifyPipeClientAuthorized(server.SafePipeHandle, requireElevated))
                    continue;

                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                readCts.CancelAfter(readTimeout);
                string? line;
                try
                {
                    line = await ReadSingleCommandLineAsync(server, readCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    continue;
                }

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
                catch (Exception ex) { AppDiagnostics.Failure("SingleInstance", "BeforeSignalFailed", ex, TraceEventType.Warning); }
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

    internal static bool IsCurrentProcessElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User?.IsWellKnown(WellKnownSidType.LocalSystemSid) == true)
            return true;
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    internal static string BuildSyncObjectSddl(string userSid, bool elevated) =>
        elevated
            ? "D:P(A;;GA;;;SY)(A;;GA;;;BA)S:(ML;;NW;;;HI)"
            : $"D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GA;;;{userSid})";

    internal static string BuildPipeSddl(string userSid, bool elevated) =>
        elevated
            ? "D:P(A;;GA;;;SY)(A;;GA;;;BA)S:(ML;;NW;;;HI)"
            : $"D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GA;;;{userSid})";

    private static string CurrentUserSid()
    {
        using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
        return identity.User?.Value ?? throw new UnauthorizedAccessException("Cannot read current user SID.");
    }

    private static Mutex CreateHardenedMutex(string mutexName)
    {
        string sddl = BuildSyncObjectSddl(CurrentUserSid(), IsCurrentProcessElevated());
        if (ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out nint descriptor, out _) == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var attrs = new SecurityAttributes
            {
                Length = Marshal.SizeOf<SecurityAttributes>(),
                SecurityDescriptor = descriptor
            };
            SafeWaitHandle handle = CreateMutexExW(ref attrs, mutexName, 0, MutexAllAccess);
            if (handle.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                handle.Dispose();
                if (err == 5) throw new UnauthorizedAccessException();
                throw new Win32Exception(err);
            }
            var mutex = new Mutex(false);
            mutex.SafeWaitHandle.Dispose();
            mutex.SafeWaitHandle = handle;
            return mutex;
        }
        finally { LocalFree(descriptor); }
    }

    private static EventWaitHandle CreateHardenedWakeEvent(string wakeEventName)
    {
        string sddl = BuildSyncObjectSddl(CurrentUserSid(), IsCurrentProcessElevated());
        if (ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out nint descriptor, out _) == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var attrs = new SecurityAttributes
            {
                Length = Marshal.SizeOf<SecurityAttributes>(),
                SecurityDescriptor = descriptor
            };
            SafeWaitHandle handle = CreateEventExW(ref attrs, wakeEventName, 0, EventAllAccess);
            if (handle.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                handle.Dispose();
                if (err == 5) throw new UnauthorizedAccessException();
                throw new Win32Exception(err);
            }
            var evt = new EventWaitHandle(false, EventResetMode.AutoReset);
            evt.SafeWaitHandle.Dispose();
            evt.SafeWaitHandle = handle;
            return evt;
        }
        finally { LocalFree(descriptor); }
    }

    private static NamedPipeServerStream CreateHardenedPipeServer(string pipeName, bool elevated)
    {
        string sddl = BuildPipeSddl(CurrentUserSid(), elevated);
        if (ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out nint descriptor, out _) == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var attrs = new SecurityAttributes
            {
                Length = Marshal.SizeOf<SecurityAttributes>(),
                SecurityDescriptor = descriptor
            };
            string fullPipePath = @"\\.\pipe\" + pipeName;
            SafePipeHandle handle = CreateNamedPipeW(
                fullPipePath,
                PipeAccessInbound | FileFlagFirstPipeInstance | FileFlagOverlapped,
                PipeTypeByte | PipeReadModeByte | PipeWait | PipeRejectRemoteClients,
                1,
                0,
                MaxCommandBytes,
                0,
                ref attrs);
            if (handle.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                handle.Dispose();
                if (err == 5) throw new UnauthorizedAccessException();
                throw new Win32Exception(err);
            }
            return new NamedPipeServerStream(PipeDirection.In, isAsync: true, isConnected: false, handle);
        }
        finally { LocalFree(descriptor); }
    }

    private static bool VerifyPipeClientAuthorized(SafePipeHandle pipeHandle, bool requireElevated)
    {
        if (GetNamedPipeClientProcessId(pipeHandle, out uint clientPid) == 0 || clientPid == 0)
            return false;
        if (!requireElevated)
            return true;

        nint processHandle = OpenProcess(ProcessQueryLimitedInformation, 0, clientPid);
        if (processHandle == 0)
            return false;
        try
        {
            if (OpenProcessToken(processHandle, TokenQuery, out nint tokenHandle) == 0 || tokenHandle == 0)
                return false;
            try
            {
                if (GetTokenInformation(tokenHandle, TokenElevationClass, out uint isElevated, sizeof(uint), out _) == 0)
                    return false;
                return isElevated != 0;
            }
            finally { CloseHandle(tokenHandle); }
        }
        finally { CloseHandle(processHandle); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public nint SecurityDescriptor;
        public int InheritHandle;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial int ConvertStringSecurityDescriptorToSecurityDescriptorW(
        string stringSecurityDescriptor,
        uint stringSdRevision,
        out nint securityDescriptor,
        out uint securityDescriptorSize);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint LocalFree(nint memory);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeWaitHandle CreateMutexExW(
        ref SecurityAttributes attributes,
        string name,
        uint flags,
        uint desiredAccess);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeWaitHandle CreateEventExW(
        ref SecurityAttributes attributes,
        string name,
        uint flags,
        uint desiredAccess);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafePipeHandle CreateNamedPipeW(
        string name,
        uint openMode,
        uint pipeMode,
        uint maxInstances,
        uint outBufferSize,
        uint inBufferSize,
        uint defaultTimeOut,
        ref SecurityAttributes securityAttributes);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint desiredAccess, int inheritHandle, uint processId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll", SetLastError = true)]
    private static partial int OpenProcessToken(nint processHandle, uint desiredAccess, out nint tokenHandle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll", SetLastError = true)]
    private static partial int GetTokenInformation(
        nint tokenHandle,
        int tokenInformationClass,
        out uint tokenInformation,
        uint tokenInformationLength,
        out uint returnLength);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int CloseHandle(nint handle);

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
