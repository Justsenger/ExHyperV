using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.ConsoleIpc;

internal sealed partial class ConsoleIpcGpuDelivery(ulong id, Func<ulong, ulong> cpu, Action<ulong> close) : IConsoleGpuDelivery
{
    private sealed record Slot(long Adapter, int Width, int Height, SafeFileHandle Handle);
    private readonly Dictionary<int, Slot> slots = [];
    private readonly object gate = new();
    private readonly object switchGate = new();
    private ulong epoch;
    private long sequence;
    private (int Slot, ulong Read, ulong Return)? ready;
    private bool disposed, switched;
    private const int ResizeFallbackTimeoutMs = 1500;
    private CancellationTokenSource? signalReader;
    private bool signalFailed;
    private ConsoleGpuMailbox? mailbox;
    private Timer? resizeFallbackTimer;
    public event Action? Available;

    internal void Attach(ulong next, int index, long adapter, int width, int height, SafeFileHandle handle)
    {
        lock (gate)
        {
            if (disposed || switched || next < epoch) return;
            if (next == 0 || index is < 0 or >= 64 || width is <= 0 or > 8192 || height is <= 0 or > 8192)
                throw new IpcFailure(IpcFailure.Incompatible);
            if (next != epoch) { Clear(); epoch = next; }
            if (slots.ContainsKey(index)) throw new IpcFailure(IpcFailure.Incompatible);
            slots.Add(index, new(adapter, width, height, Duplicate(handle)));
        }
    }

    internal void Ready(ulong epoch, int index, long next, ulong read, ulong release)
    {
        lock (gate)
        {
            if (disposed || switched || epoch != this.epoch || next <= sequence || !slots.ContainsKey(index)) return;
            sequence = next;
            ready = (index, read, release);
        }
        Available?.Invoke();
    }

    internal void AttachSignals(ulong forEpoch, SafeFileHandle handle)
    {
        lock (gate)
        {
            if (disposed || switched || forEpoch < epoch) return;
            if (forEpoch == 0 || forEpoch != epoch || slots.Count == 0 || signalReader != null || mailbox != null)
                throw new IpcFailure(IpcFailure.Incompatible);
            var copy = Duplicate(handle);
            try
            {
                var stream = new FileStream(copy, FileAccess.Read, 1, isAsync: true);
                var reader = new CancellationTokenSource();
                signalReader = reader;
                signalFailed = false;
                _ = Task.Run(() => ReadSignals(forEpoch, stream, reader));
            }
            catch { copy.Dispose(); throw; }
        }
    }

    private async Task ReadSignals(ulong forEpoch, FileStream stream, CancellationTokenSource reader)
    {
        byte[] buffer = new byte[28];
        try
        {
            while (true)
            {
                await stream.ReadExactlyAsync(buffer, reader.Token).ConfigureAwait(false);
                int index = BinaryPrimitives.ReadInt32LittleEndian(buffer);
                long next = BinaryPrimitives.ReadInt64LittleEndian(buffer.AsSpan(4));
                ulong read = BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(12));
                ulong release = BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(20));
                if (read == release || next <= 0 || index is < 0 or >= 64)
                    throw new IpcFailure(IpcFailure.Incompatible);
                Ready(forEpoch, index, next, read, release);
            }
        }
        catch (OperationCanceledException) when (reader.IsCancellationRequested) { }
        catch (IOException) { }
        finally
        {
            bool failed;
            lock (gate)
            {
                failed = signalReader == reader;
                if (failed)
                {
                    signalReader = null;
                    ready = null;
                    signalFailed = true;
                }
            }
            stream.Dispose();
            reader.Dispose();
            if (failed) Available?.Invoke();
        }
    }

    public ConsoleGpuFrame? TakeLatest()
    {
        lock (gate)
        {
            if (signalFailed) throw new IOException("EXT-GPU");
            if (ready is not { } frame) return null;
            ready = null;
            var slot = slots[frame.Slot];
            var result = new ConsoleGpuFrame(slot.Adapter, epoch, frame.Slot, sequence, slot.Width, slot.Height, Duplicate(slot.Handle), frame.Read, frame.Return);
            if (mailbox is { } active)
            {
                try { result.SetLease(active); }
                catch { result.Dispose(); throw; }
            }
            return result;
        }
    }

    internal void AttachLease(ulong forEpoch, SafeFileHandle section, SafeFileHandle readyEvent, SafeFileHandle ack)
    {
        lock (gate)
        {
            if (disposed || switched || forEpoch < epoch) return;
            if (forEpoch != epoch || slots.Count == 0 || mailbox != null || signalReader != null || resizeFallbackTimer != null)
                throw new IpcFailure(IpcFailure.Incompatible);
            var next = new ConsoleGpuMailbox(section, readyEvent, ack);
            mailbox = next;
            _ = Task.Factory.StartNew(() => next.Read(forEpoch, (slot, seq) => Ready(forEpoch, slot, seq, 0, 0), resizePending =>
            {
                bool notifyNow = false;
                Timer? replacedTimer = null;
                lock (gate)
                {
                    if (mailbox != next) return;
                    mailbox = null;
                    ready = null;
                    if (resizePending && !disposed && !switched)
                    {
                        replacedTimer = resizeFallbackTimer;
                        resizeFallbackTimer = new Timer(_ => OnResizeFallbackTimeout(forEpoch),
                            null, ResizeFallbackTimeoutMs, Timeout.Infinite);
                    }
                    else
                    {
                        signalFailed = true;
                        notifyNow = true;
                    }
                }
                replacedTimer?.Dispose();
                if (notifyNow) Available?.Invoke();
            }), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
    }

    private void OnResizeFallbackTimeout(ulong expiredEpoch)
    {
        bool notify = false;
        Timer? done = null;
        lock (gate)
        {
            if (disposed || switched || epoch != expiredEpoch || mailbox != null || signalReader != null) return;
            done = resizeFallbackTimer;
            resizeFallbackTimer = null;
            signalFailed = true;
            ready = null;
            notify = true;
        }
        done?.Dispose();
        if (notify) Available?.Invoke();
    }

    internal static SafeFileHandle Duplicate(SafeFileHandle source)
    {
        if (!DuplicateHandle(-1, source, -1, out var copy, 0, false, 2)) throw new IOException("EXT-HANDLE");
        return copy;
    }

    internal void MarkUnavailable()
    {
        Timer? timer;
        lock (gate)
        {
            if (disposed || switched) return;
            timer = resizeFallbackTimer;
            resizeFallbackTimer = null;
            signalFailed = true;
            ready = null;
        }
        timer?.Dispose();
        Available?.Invoke();
    }

    public ulong RequestCpu()
    {
        // Coalesce concurrent fallback requests without holding the slot lock across a pipe round trip.
        lock (switchGate) return SwitchToCpu();
    }

    private ulong SwitchToCpu()
    {
        ulong previous;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (switched) return epoch;
            previous = epoch;
        }
        ulong next = cpu(id);
        lock (gate)
        {
            if (next <= previous) throw new IpcFailure(IpcFailure.Incompatible);
            switched = true;
            Clear();
            return epoch = next;
        }
    }

    private void Clear()
    {
        signalFailed = false;
        resizeFallbackTimer?.Dispose();
        resizeFallbackTimer = null;
        mailbox?.Stop();
        mailbox = null;
        var reader = signalReader;
        signalReader = null;
        reader?.Cancel();
        foreach (var slot in slots.Values) slot.Handle.Dispose();
        slots.Clear();
        ready = null;
        sequence = 0;
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            Clear();
        }
        close(id);
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DuplicateHandle(nint from, SafeFileHandle source, nint to,
        out SafeFileHandle result, uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint options);
}
