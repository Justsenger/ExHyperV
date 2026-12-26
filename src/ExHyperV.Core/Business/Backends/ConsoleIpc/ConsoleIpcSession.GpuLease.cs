using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.ConsoleIpc;

internal sealed partial class ConsoleIpcSession
{
    private void AttachGpuLease(IpcReader r)
    {
        ulong transfer = r.ReadUInt64();
        long section = r.ReadInt64(), signal = r.ReadInt64(), release = r.ReadInt64();
        ulong id = r.ReadUInt64(), epoch = r.ReadUInt64();
        if ((pipe!.Features & ConsoleIpcWire.DirectGpuLease) == 0 || transfer == 0 || id == 0 || epoch == 0 ||
            !ValidTransferredHandle(section) || !ValidTransferredHandle(signal) || !ValidTransferredHandle(release) ||
            section == signal || section == release || signal == release || r.BaseStream.Position != r.BaseStream.Length)
            throw new IpcFailure(IpcFailure.Incompatible);
        if (transfer > lastTransfer)
        {
            lastTransfer = transfer;
            using var map = new SafeFileHandle((nint)section, true);
            using var ready = new SafeFileHandle((nint)signal, true);
            using var ack = new SafeFileHandle((nint)release, true);
            if (!stopping && !SessionGrant.IsCancellationRequested && control.CanView && Video != null &&
                deliveries.TryGetValue(id, out var delivery)) delivery.AttachLease(epoch, map, ready, ack);
        }
        Queue(IpcMessage.TransferAck, w => w.Write(transfer));
    }
}

internal sealed unsafe partial class ConsoleGpuMailbox
{
    private readonly object lifetime = new();
    private readonly ManualResetEvent stop = new(false);
    private readonly Signal ready;
    private readonly SafeFileHandle ack;
    private readonly ConsoleMappedView view;
    private bool closed;
    private int refs = 1;

    private sealed class Signal : WaitHandle
    {
        internal Signal(SafeFileHandle handle)
        {
            using var copy = ConsoleIpcGpuDelivery.Duplicate(handle);
            SafeWaitHandle = new SafeWaitHandle(copy.DangerousGetHandle(), true);
            copy.SetHandleAsInvalid();
        }
    }

    internal ConsoleGpuMailbox(SafeFileHandle map, SafeFileHandle notify, SafeFileHandle release)
    {
        ready = new Signal(notify);
        try
        {
            ack = ConsoleIpcGpuDelivery.Duplicate(release);
            view = ConsoleIpcMemory.MapVerifiedSection(map, 6, 8192, writable: true);
        }
        catch { view?.Dispose(); ack?.Dispose(); ready.Dispose(); stop.Dispose(); throw; }
    }

    internal void Read(ulong epoch, Action<int, long> publish, Action ended) =>
        Read(epoch, publish, _ => ended());

    internal void Read(ulong epoch, Action<int, long> publish, Action<bool> ended)
    {
        long previous = 0;
        bool resizePending = false;
        WaitHandle[] signals = [stop, ready];
        long* box = (long*)view.DangerousGetHandle();
        try
        {
            while (WaitHandle.WaitAny(signals) == 1)
            {
                int stopped = Volatile.Read(ref ((int*)box)[7]);
                if (stopped != 0)
                {
                    resizePending = stopped == 2;
                    break;
                }
                long commit = Volatile.Read(ref box[0]);
                ulong actualEpoch = (ulong)box[1];
                long sequence = box[2];
                int slot = ((int*)box)[6];
                Thread.MemoryBarrier();
                if (commit != Volatile.Read(ref box[0]) || (commit & 1) != 0) continue;
                if (actualEpoch != epoch || sequence <= 0 || sequence != commit / 2 || slot is < 0 or >= 64) break;
                if (sequence <= previous) continue;
                previous = sequence;
                publish(slot, sequence);
            }
        }
        finally
        {
            lock (lifetime)
            {
                closed = true;
                ReleaseReference();
                ready.Dispose(); stop.Dispose();
            }
            ended(resizePending);
        }
    }

    internal bool MarkInFlight(long sequence)
    {
        lock (lifetime)
        {
            if (refs == 0 || closed) return false;
            nint addr = view.DangerousGetHandle();
            Interlocked.Exchange(ref ((long*)addr)[5], sequence);
            return Volatile.Read(ref ((int*)addr)[7]) == 0;
        }
    }

    internal Completion RetainCompletion(long sequence)
    {
        lock (lifetime)
        {
            if (refs == 0) throw new IOException("EXT-GPU");
            var token = new Completion(this, sequence);
            refs++;
            return token;
        }
    }

    internal sealed class Completion(ConsoleGpuMailbox mailbox, long sequence) : IConsoleGpuLeaseToken
    {
        private ConsoleGpuMailbox? owner = mailbox;
        public void Complete() => Interlocked.Exchange(ref owner, null)?.Finish(sequence);
        internal void Abandon() => Dispose();
        public void Dispose() => Interlocked.Exchange(ref owner, null)?.Finish(null);
    }

    private void Finish(long? sequence)
    {
        lock (lifetime)
        {
            if (sequence.HasValue)
            {
                nint addr = view.DangerousGetHandle();
                Interlocked.Exchange(ref ((long*)addr)[4], sequence.Value);
                _ = SetEvent(ack);
            }
            ReleaseReference();
        }
    }

    // Called with lifetime held.
    private void ReleaseReference()
    {
        if (--refs != 0) return;
        view.Dispose();
        ack.Dispose();
    }

    internal void Stop()
    {
        lock (lifetime) { if (!closed) { closed = true; stop.Set(); } }
    }

    [LibraryImport("kernel32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetEvent(SafeFileHandle signal);
}
