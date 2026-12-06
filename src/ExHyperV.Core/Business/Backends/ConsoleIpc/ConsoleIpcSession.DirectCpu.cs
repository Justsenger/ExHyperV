using ExHyperV.Services;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.ConsoleIpc;

internal sealed partial class ConsoleIpcSession
{
    private sealed class FrameSignal : WaitHandle
    {
        internal FrameSignal(nint value) => SafeWaitHandle = new SafeWaitHandle(value, ownsHandle: true);
    }

    private FrameSignal? directSignal;
    private ManualResetEvent? stopDirectWait;

    // Called under gate. Transfer IDs share the sequence used by all attachments.
    private void AttachDirectCpu(IpcReader r)
    {
        ulong transfer = r.ReadUInt64();
        long mapping = r.ReadInt64(), signal = r.ReadInt64();
        ulong epoch = r.ReadUInt64();
        int bytes = r.ReadInt32(), slots = r.ReadInt32(), stride = r.ReadInt32();
        if (transfer == 0 || epoch == 0 || r.BaseStream.Position != r.BaseStream.Length ||
            mapping == signal || !ValidTransferredHandle(mapping) || !ValidTransferredHandle(signal))
            throw new IpcFailure(IpcFailure.Incompatible);
        if (transfer > lastTransfer)
        {
            lastTransfer = transfer;
            using var section = new SafeFileHandle((nint)mapping, true);
            var nextSignal = new FrameSignal((nint)signal);
            try
            {
                if (!stopping && !SessionGrant.IsCancellationRequested && control.CanView && Video != null &&
                    epoch >= minimumCpuEpoch && (ring == null || epoch > ring.Epoch))
                {
                    var next = new ConsoleIpcCpuRing(section, epoch, bytes, slots, stride);
                    StopDirectCpu();
                    ring?.Dispose();
                    ring = next;
                    latest?.Dispose();
                    latest = null;
                    var stopWait = new ManualResetEvent(false);
                    try
                    {
                        _ = Task.Factory.StartNew(() => ReadDirectFrames(nextSignal, stopWait),
                            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                    }
                    catch { stopWait.Dispose(); throw; }
                    directSignal = nextSignal;
                    stopDirectWait = stopWait;
                }
            }
            finally { if (directSignal != nextSignal) nextSignal.Dispose(); }
        }
        Queue(IpcMessage.TransferAck, w => w.Write(transfer));
    }

    private static bool ValidTransferredHandle(long handle) =>
        handle is > 0 and <= uint.MaxValue && (handle & 3) == 0;

    private void ReadDirectFrames(FrameSignal signal, ManualResetEvent stopWait)
    {
        try
        {
            WaitHandle[] signals = [stopWait, signal];
            while (WaitHandle.WaitAny(signals) == 1)
            {
                ConsoleIpcCpuRing active;
                long previous;
                lock (gate)
                {
                    if (stopping || directSignal != signal || !control.CanView || SessionGrant.IsCancellationRequested) return;
                    active = ring!;
                    previous = latest?.Sequence ?? 0;
                }
                // Copy outside the session lock. Serialize emission so an exiting
                // older-epoch reader thread can never overtake a newer epoch frame.
                using var frame = active.ReadLatestFull(previous);
                if (frame == null) continue;
                lock (frameEmitGate)
                {
                    lock (gate)
                    {
                        if (stopping || directSignal != signal || active.Epoch < minimumCpuEpoch ||
                            !control.CanView || SessionGrant.IsCancellationRequested) return;
                        latest?.Dispose();
                        latest = frame.Retain();
                    }
                    Raise(FrameReceived, frame);
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            lock (gate) if (directSignal == signal) pipe?.Dispose();
        }
        finally
        {
            lock (gate)
            {
                if (directSignal == signal) { directSignal = null; stopDirectWait = null; }
            }
            stopWait.Dispose();
            signal.Dispose();
        }
    }

    private void StopDirectCpu()
    {
        stopDirectWait?.Set();
        stopDirectWait = null;
        directSignal = null;
    }
}
