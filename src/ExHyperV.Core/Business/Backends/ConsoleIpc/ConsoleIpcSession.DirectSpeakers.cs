using System.Runtime.InteropServices;
using ExHyperV.Services;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.ConsoleIpc;

internal sealed partial class ConsoleIpcSession
{
    private ManualResetEvent? speakerStop;
    private void StopDirectSpeakers() { speakerStop?.Set(); speakerStop = null; }

    private void AttachDirectSpeakers(IpcReader r)
    {
        ulong transfer = r.ReadUInt64();
        long raw = r.ReadInt64(), ready = r.ReadInt64();
        ulong epoch = r.ReadUInt64();
        int bytes = r.ReadInt32(), slots = r.ReadInt32(), stride = r.ReadInt32();
        if ((pipe!.Features & ConsoleIpcWire.DirectSpeakers) == 0 || transfer == 0 || epoch == 0 ||
            !ValidTransferredHandle(raw) || !ValidTransferredHandle(ready) || raw == ready ||
            slots is < 2 or > 256 || stride is < 256 or > (1 << 20) || stride % 8 != 0 ||
            bytes != 64L + (long)slots * stride || bytes > (16 << 20) || r.BaseStream.Position != r.BaseStream.Length)
            throw new IpcFailure(IpcFailure.Incompatible);
        if (transfer > lastTransfer)
        {
            lastTransfer = transfer;
            using var section = new SafeFileHandle((nint)raw, true);
            var signal = new FrameSignal((nint)ready);
            ConsoleMappedView? view = null;
            ManualResetEvent? stopRead = null;
            try
            {
                if (control.CanView && !stopping && !SessionGrant.IsCancellationRequested && outputAvailable)
                {
                    view = ConsoleIpcMemory.MapVerifiedSection(section, 4, (nuint)bytes, writable: false);
                    StopDirectSpeakers();
                    stopRead = new(false);
                    speakerStop = stopRead;
                    _ = Task.Factory.StartNew(() => ReadSpeakers(view, signal, stopRead, slots, stride),
                        CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                }
            }
            catch { if (speakerStop == stopRead) speakerStop = null; throw; }
            finally
            {
                if (stopRead == null || speakerStop != stopRead) { signal.Dispose(); view?.Dispose(); stopRead?.Dispose(); }
            }
        }
        Queue(IpcMessage.TransferAck, w => w.Write(transfer));
    }

    private unsafe void ReadSpeakers(ConsoleMappedView view, FrameSignal ready, ManualResetEvent stopRead, int slots, int stride)
    {
        long cursor = 0;
        bool ended;
        try
        {
            byte* head = (byte*)view.DangerousGetHandle();
            WaitHandle[] wake = [stopRead, ready];
            bool Deliver(ConsoleAudioPacket packet)
            {
                lock (gate)
                    if (speakerStop != stopRead || stopping || !control.CanView || SessionGrant.IsCancellationRequested || !outputAvailable)
                        return false;
                Raise(AudioReceived, packet);
                return true;
            }

            while (WaitHandle.WaitAny(wake) == 1)
                if (!ConsumeSpeakerFrames(head, slots, stride, ref cursor, Deliver)) return;
        }
        finally
        {
            lock (gate)
            {
                ended = speakerStop == stopRead;
                if (ended) { speakerStop = null; outputAvailable = false; }
            }
            view.Dispose(); ready.Dispose(); stopRead.Dispose();
            if (ended) Raise(OutputAvailability, false);
        }
    }

    internal static unsafe bool ConsumeSpeakerFrames(byte* head, int slots, int stride,
        ref long cursor, Func<ConsoleAudioPacket, bool> deliver)
    {
        bool CanRead(long published, long position) =>
            published >= position && published <= long.MaxValue / 2 && published - position <= slots &&
            Volatile.Read(ref *(long*)(head + 8)) == 0;

        long tail = Volatile.Read(ref *(long*)head);
        if (!CanRead(tail, cursor)) return false;
        while (cursor < tail)
        {
            long expected = (cursor + 1) * 2;
            byte* slot = head + 64 + cursor % slots * stride;
            ConsoleAudioPacket? packet = null;
            if (Volatile.Read(ref *(long*)slot) == expected)
            {
                var format = new ConsoleAudioFormat(*(int*)(slot + 8), *(int*)(slot + 12),
                    (ConsoleAudioSampleFormat)(*(int*)(slot + 16)));
                int length = *(int*)(slot + 20);
                long ticks = *(long*)(slot + 24);
                if (ConsolePayload.TryGetAudioFrameAlignment(format, out int alignment) &&
                    ticks >= 0 && length > 0 && length <= stride - 32 && length % alignment == 0)
                    packet = new ConsoleAudioPacket(format, new ReadOnlySpan<byte>(slot + 32, length), cursor + 1, TimeSpan.FromTicks(ticks));

                // A malformed header is terminal only when both commit reads agree.
                Thread.MemoryBarrier();
                if (Volatile.Read(ref *(long*)slot) == expected)
                {
                    if (packet == null || !CanRead(Volatile.Read(ref *(long*)head), cursor)) return false;
                    cursor++;
                    if (!deliver(packet)) return false;
                    continue;
                }
            }

            // A torn slot consumes one sequence, without terminating the subscription.
            if (!CanRead(Volatile.Read(ref *(long*)head), cursor)) return false;
            cursor++;
        }
        return true;
    }
}
