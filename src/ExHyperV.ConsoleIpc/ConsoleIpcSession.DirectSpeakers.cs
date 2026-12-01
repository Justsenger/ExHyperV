using System.Runtime.InteropServices;
using ExHyperV.Services;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.ConsoleIpc;

internal sealed partial class ConsoleIpcSession
{
    private sealed class SpeakerView : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SpeakerView() : base(true) { }
        protected override bool ReleaseHandle() => UnmapViewOfFile(handle);
        [DllImport("kernel32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool UnmapViewOfFile(nint address);
        [DllImport("kernel32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern SpeakerView MapViewOfFile(SafeFileHandle section, uint access, uint high, uint low, nuint size);
    }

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
            SpeakerView? view = null;
            ManualResetEvent? stopRead = null;
            try
            {
                if (control.CanView && !stopping && !SessionGrant.IsCancellationRequested && outputAvailable)
                {
                    view = SpeakerView.MapViewOfFile(section, 4, 0, 0, (nuint)bytes);
                    if (view.IsInvalid) throw new IpcFailure(IpcFailure.Incompatible);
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

    private unsafe void ReadSpeakers(SpeakerView view, FrameSignal ready, ManualResetEvent stopRead, int slots, int stride)
    {
        long cursor = 0;
        bool ended;
        try
        {
            byte* head = (byte*)view.DangerousGetHandle();
            WaitHandle[] wake = [stopRead, ready];
            while (WaitHandle.WaitAny(wake) == 1)
            {
                long tail = Volatile.Read(ref *(long*)head);
                if (tail < cursor || tail > long.MaxValue / 2 || tail - cursor > slots ||
                    Volatile.Read(ref *(long*)(head + 8)) != 0) return;
                while (cursor < tail)
                {
                    long expected = (cursor + 1) * 2;
                    byte* slot = head + 64 + cursor % slots * stride;
                    if (Volatile.Read(ref *(long*)slot) != expected) return;
                    var format = new ConsoleAudioFormat(*(int*)(slot + 8), *(int*)(slot + 12),
                        (ConsoleAudioSampleFormat)(*(int*)(slot + 16)));
                    int length = *(int*)(slot + 20);
                    long ticks = *(long*)(slot + 24);
                    if (format.SampleRate is <= 0 or > 384000 || format.Channels is <= 0 or > 32 ||
                        !Enum.IsDefined(format.SampleFormat) || ticks < 0 || length <= 0 || length > stride - 32 ||
                        length % (format.Channels * (format.SampleFormat == ConsoleAudioSampleFormat.Signed16LittleEndian ? 2 : 4)) != 0)
                        return;
                    var packet = new ConsoleAudioPacket(format, new ReadOnlySpan<byte>(slot + 32, length), ++cursor, TimeSpan.FromTicks(ticks));
                    Thread.MemoryBarrier();
                    if (Volatile.Read(ref *(long*)slot) != expected || Volatile.Read(ref *(long*)(head + 8)) != 0) return;
                    lock (gate)
                        if (speakerStop != stopRead || stopping || !control.CanView || SessionGrant.IsCancellationRequested || !outputAvailable) return;
                    Raise(AudioReceived, packet);
                }
            }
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
}
