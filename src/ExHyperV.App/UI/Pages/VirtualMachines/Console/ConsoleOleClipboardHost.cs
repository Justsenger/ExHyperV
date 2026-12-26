using System.Diagnostics;
using ExHyperV.App.Diagnostics;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using ExHyperV.Services;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

/// <summary>
/// Hosts guest-to-host OLE file clipboard objects (<see cref="ConsoleFileDataObject"/> and
/// <see cref="ConsoleFileStream"/>) on a dedicated OLE-initialized STA thread with a Win32
/// message pump so cross-process Explorer paste reads never block the WinUI 3 UI thread.
/// </summary>
internal sealed unsafe partial class ConsoleOleClipboardHost : IDisposable
{
    private const uint QsAllInput = 0x04FF;
    private const uint MwmoInputAvailable = 0x0004;
    private const uint PmRemove = 0x0001;

    private readonly ConcurrentQueue<Action> work = new();
    private readonly AutoResetEvent wake = new(false);
    private readonly object startGate = new();
    private Thread? thread;
    private nint oleObject;
    private uint publishedSequence;
    private int disposed;

    internal bool OwnsClipboard
    {
        get
        {
            uint seq = Volatile.Read(ref publishedSequence);
            return seq != 0 && GetClipboardSequenceNumber() == seq;
        }
    }

    internal Task<uint> PublishAsync(ConsoleRemoteFiles files, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (Volatile.Read(ref disposed) != 0)
            return Task.FromException<uint>(new ObjectDisposedException(nameof(ConsoleOleClipboardHost)));
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<uint>(cancellationToken);

        EnsureStarted();
        var tcs = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
        work.Enqueue(() =>
        {
            try
            {
                if (Volatile.Read(ref disposed) != 0)
                {
                    tcs.TrySetException(new ObjectDisposedException(nameof(ConsoleOleClipboardHost)));
                    return;
                }
                if (cancellationToken.IsCancellationRequested)
                {
                    tcs.TrySetCanceled(cancellationToken);
                    return;
                }

                nint next = (nint)ComInterfaceMarshaller<IShellDataObject>.ConvertToUnmanaged(new ConsoleFileDataObject(files));
                try
                {
                    Marshal.ThrowExceptionForHR(OleSetClipboard(next));
                    ReleaseOleObjectOnSta();
                    oleObject = next;
                    next = 0;
                    uint seq = GetClipboardSequenceNumber();
                    Volatile.Write(ref publishedSequence, seq);
                    tcs.TrySetResult(seq);
                }
                finally
                {
                    if (next != 0) ComInterfaceMarshaller<IShellDataObject>.Free((void*)next);
                }
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
            finally
            {
                registration.Dispose();
            }
        });
        SignalWake();
        return tcs.Task;
    }

    internal void Release(bool clearClipboard = false)
    {
        Volatile.Write(ref publishedSequence, 0);
        if (Volatile.Read(ref disposed) != 0) return;
        if (Volatile.Read(ref thread) == null) return;

        work.Enqueue(() =>
        {
            if (clearClipboard && oleObject != 0 && OleIsCurrentClipboard(oleObject) == 0)
                OleSetClipboard(0);
            ReleaseOleObjectOnSta();
        });
        SignalWake();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        Volatile.Write(ref publishedSequence, 0);
        Thread? worker;
        lock (startGate)
        {
            worker = thread;
            thread = null;
        }
        SignalWake();
        if (worker != null && worker != Thread.CurrentThread)
            worker.Join(TimeSpan.FromMilliseconds(500));
        wake.Dispose();
    }

    private void EnsureStarted()
    {
        if (Volatile.Read(ref thread) != null) return;
        lock (startGate)
        {
            if (thread != null || Volatile.Read(ref disposed) != 0) return;
            var worker = new Thread(RunStaLoop)
            {
                IsBackground = true,
                Name = "ExHyperV.GuestFileClipboard"
            };
            worker.SetApartmentState(ApartmentState.STA);
            thread = worker;
            worker.Start();
        }
    }

    private void RunStaLoop()
    {
        bool oleInitialized = OleInitialize(0) >= 0;
        try
        {
            while (true)
            {
                DrainPendingWork();
                PumpMessages();
                if (Volatile.Read(ref disposed) != 0)
                    break;

                bool handleAcquired = false;
                var safeHandle = wake.SafeWaitHandle;
                try
                {
                    safeHandle.DangerousAddRef(ref handleAcquired);
                    nint handle = safeHandle.DangerousGetHandle();
                    MsgWaitForMultipleObjectsEx(1, &handle, 100, QsAllInput, MwmoInputAvailable);
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                finally
                {
                    if (handleAcquired) safeHandle.DangerousRelease();
                }
            }
        }
        finally
        {
            DrainPendingWork();
            if (oleInitialized)
            {
                if (oleObject != 0 && OleIsCurrentClipboard(oleObject) == 0)
                    OleSetClipboard(0);
                ReleaseOleObjectOnSta();
                OleUninitialize();
            }
            else
            {
                ReleaseOleObjectOnSta();
            }
        }
    }

    private void DrainPendingWork()
    {
        while (work.TryDequeue(out var action))
        {
            try { action(); }
            catch (Exception ex)
            {
                if (ex is not OperationCanceledException) AppDiagnostics.Failure("Clipboard", "DispatchFailed", ex, TraceEventType.Warning);
            }
        }
    }

    private static void PumpMessages()
    {
        while (PeekMessageW(out Msg msg, 0, 0, 0, PmRemove) != 0)
        {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    }

    private void ReleaseOleObjectOnSta()
    {
        if (oleObject != 0)
        {
            ComInterfaceMarshaller<IShellDataObject>.Free((void*)oleObject);
            oleObject = 0;
        }
    }

    private void SignalWake()
    {
        try { wake.Set(); }
        catch (ObjectDisposedException) { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public nint hwnd;
        public uint message;
        public nuint wParam;
        public nint lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ole32.dll")] private static partial int OleInitialize(nint reserved);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ole32.dll")] private static partial void OleUninitialize();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ole32.dll")] private static partial int OleSetClipboard(nint dataObject);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ole32.dll")] private static partial int OleIsCurrentClipboard(nint dataObject);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")] private static partial uint GetClipboardSequenceNumber();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")] private static partial uint MsgWaitForMultipleObjectsEx(uint count, nint* handles, uint timeoutMs, uint wakeMask, uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")] private static partial int PeekMessageW(out Msg msg, nint hwnd, uint filterMin, uint filterMax, uint remove);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")] private static partial int TranslateMessage(Msg* msg);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")] private static partial nint DispatchMessageW(Msg* msg);
}
