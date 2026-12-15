using System.Runtime.InteropServices;
using ExHyperV.App.Localization;
using ExHyperV.Services;
using Microsoft.UI.Dispatching;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

// CALLBACK_NULL keeps WinMM from calling managed code. Prepared WAVEHDRs and their PCM
// storage stay at stable addresses until the driver returns them. All WinMM calls run
// on a dedicated worker thread so audiodg.exe / WinMM RPC stalls can never hang the UI.
internal sealed unsafe partial class ConsolePlayback : IDisposable
{
    private const int MaxQueuedPackets = 12;

    private readonly IConsoleAudioOutput output;
    private readonly Action<Action> postUi;
    private readonly Action changed;
    private readonly Action<string> notify;
    private readonly Action<ConsoleAudioPacket>? playOverride;
    private readonly Action? resetOverride;
    private readonly Lock queueGate = new();
    private readonly Queue<ConsoleAudioPacket> pendingPackets = new();
    private readonly AutoResetEvent wake = new(false);

    private Queue<nint> playing = new();
    private ConsoleAudioFormat? format;
    private nint device;
    private int playingBytes;
    private Thread? worker;
    private bool pendingReset, workerStop, wakeDisposed;
    private bool muted, failed;
    private volatile bool disposed;

    internal ConsolePlayback(IConsoleAudioOutput output, DispatcherQueue dispatcher, bool muted,
        Action changed, Action<string> notify)
        : this(output, action => _ = dispatcher.TryEnqueue(() => action()), muted, changed, notify)
    {
    }

    internal ConsolePlayback(IConsoleAudioOutput output, Action<Action> postUi, bool muted,
        Action changed, Action<string> notify,
        Action<ConsoleAudioPacket>? playOverride = null, Action? resetOverride = null)
    {
        this.output = output;
        this.postUi = postUi;
        this.muted = muted;
        this.changed = changed;
        this.notify = notify;
        this.playOverride = playOverride;
        this.resetOverride = resetOverride;
        output.AvailabilityChanged += OnAvailability;
        output.AudioReceived += Receive;
    }

    internal bool Available => output.IsAvailable;

    private void OnAvailability(bool available)
    {
        lock (queueGate)
        {
            if (disposed) return;
            failed = false;
            if (!available)
            {
                pendingPackets.Clear();
                pendingReset = true;
                if (worker != null) SignalWakeLocked();
            }
        }
        postUi(() =>
        {
            if (!disposed) changed();
        });
    }

    private void Receive(ConsoleAudioPacket packet)
    {
        lock (queueGate)
        {
            if (disposed || muted || failed || !output.IsAvailable) return;
            if (pendingPackets.Count >= MaxQueuedPackets) return;
            pendingPackets.Enqueue(packet);
            EnsureWorkerLocked();
            SignalWakeLocked();
        }
    }

    internal void SetMuted(bool value)
    {
        lock (queueGate)
        {
            if (disposed) return;
            muted = value;
            failed = false;
            if (muted)
            {
                pendingPackets.Clear();
                pendingReset = true;
                if (worker != null) SignalWakeLocked();
            }
        }
    }

    private void EnsureWorkerLocked()
    {
        if (worker != null || disposed || workerStop) return;
        worker = new Thread(RunLoop)
        {
            IsBackground = true,
            Name = "ExHyperV Console Audio Out"
        };
        worker.Start();
    }

    private void SignalWakeLocked()
    {
        if (!wakeDisposed) wake.Set();
    }

    private void RunLoop()
    {
        try
        {
            while (true)
            {
                ConsoleAudioPacket? packet = null;
                bool doReset = false;
                bool shouldWait = false;

                lock (queueGate)
                {
                    if (workerStop || disposed) break;
                    if (pendingReset)
                    {
                        doReset = true;
                        pendingReset = false;
                    }
                    else if (!muted && !failed && pendingPackets.Count > 0)
                    {
                        packet = pendingPackets.Dequeue();
                    }
                    else
                    {
                        shouldWait = true;
                    }
                }

                if (doReset)
                {
                    ResetDevice();
                    continue;
                }

                if (packet != null)
                {
                    if (disposed || !output.IsAvailable) continue;
                    try
                    {
                        if (playOverride != null) playOverride(packet);
                        else Play(packet);
                    }
                    catch (Exception)
                    {
                        ResetDevice();
                        lock (queueGate)
                        {
                            failed = true;
                            pendingPackets.Clear();
                        }
                        postUi(() =>
                        {
                            if (!disposed) notify(L10n.Get("Console_AudioFailed"));
                        });
                    }
                    continue;
                }

                if (shouldWait)
                {
                    if (device != 0 && playing.Count > 0)
                    {
                        playingBytes -= Reclaim(device, playing);
                        wake.WaitOne(120);
                    }
                    else
                    {
                        wake.WaitOne();
                    }
                }
            }
        }
        finally
        {
            try { ResetDevice(); } catch { }
            lock (queueGate)
            {
                if (!wakeDisposed)
                {
                    wakeDisposed = true;
                    wake.Dispose();
                }
            }
        }
    }

    private void Play(ConsoleAudioPacket packet)
    {
        if (format != packet.Format)
        {
            ResetDevice();
            bool floating = packet.Format.SampleFormat == ConsoleAudioSampleFormat.Float32LittleEndian;
            ushort align = checked((ushort)(packet.Format.Channels * (floating ? 4 : 2)));
            var descriptor = new WaveFormat
            {
                Tag = (ushort)(floating ? 3 : 1), Channels = (ushort)packet.Format.Channels,
                Rate = (uint)packet.Format.SampleRate, BytesPerSecond = (uint)(packet.Format.SampleRate * align),
                Alignment = align, Bits = (ushort)(floating ? 32 : 16)
            };
            Check(waveOutOpen(out device, uint.MaxValue, &descriptor, 0, 0, 0));
            format = packet.Format;
        }
        playingBytes -= Reclaim(device, playing);
        int length = packet.Samples.Length;
        int quarterSecond = format.SampleRate * format.Channels * (format.SampleFormat == ConsoleAudioSampleFormat.Float32LittleEndian ? 4 : 2) / 4;
        if (length == 0 || playingBytes > quarterSecond) return;
        var header = (WaveHeader*)NativeMemory.AllocZeroed((nuint)(sizeof(WaveHeader) + length));
        header->Data = (nint)(header + 1);
        header->Length = (uint)length;
        packet.Samples.CopyTo(new Span<byte>(header + 1, length));
        uint result = waveOutPrepareHeader(device, header, (uint)sizeof(WaveHeader));
        if (result != 0) { NativeMemory.Free(header); Check(result); }
        // Reset owns the prepared header even if waveOutWrite fails.
        playing.Enqueue((nint)header);
        playingBytes += length;
        Check(waveOutWrite(device, header, (uint)sizeof(WaveHeader)));
    }

    private static int Reclaim(nint device, Queue<nint> headers)
    {
        int releasedBytes = 0;
        while (headers.TryPeek(out var address))
        {
            var header = (WaveHeader*)address;
            int length = (int)header->Length;
            uint result = waveOutUnprepareHeader(device, header, (uint)sizeof(WaveHeader));
            if (!ConsoleWaveBuffers.TryReleaseHeader(ref address, result)) break;
            headers.Dequeue();
            releasedBytes += length;
        }
        return releasedBytes;
    }

    private void ResetDevice()
    {
        if (resetOverride != null)
        {
            resetOverride();
            return;
        }
        if (device == 0) return;
        nint currentDevice = device;
        var headers = playing;
        device = 0;
        format = null;
        playing = new();
        playingBytes = 0;

        ConsoleWaveBuffers.FinishCleanup(() =>
        {
            _ = waveOutReset(currentDevice);
            Reclaim(currentDevice, headers);
            return headers.Count == 0 && ConsoleWaveBuffers.DriverReleased(waveOutClose(currentDevice));
        });
    }

    private static void Check(uint result)
    {
        if (result != 0) throw new IOException(result.ToString());
    }

    public void Dispose()
    {
        lock (queueGate)
        {
            if (disposed) return;
            disposed = true;
            workerStop = true;
            pendingReset = true;
            pendingPackets.Clear();
            if (worker != null)
            {
                SignalWakeLocked();
            }
            else if (!wakeDisposed)
            {
                wakeDisposed = true;
                wake.Dispose();
            }
        }
        output.AudioReceived -= Receive;
        output.AvailabilityChanged -= OnAvailability;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort Tag, Channels;
        public uint Rate, BytesPerSecond;
        public ushort Alignment, Bits, ExtraSize;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        public nint Data;
        public uint Length, Recorded;
        public nuint User;
        public uint Flags, Loops;
        public nint Next;
        public nuint Reserved;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("winmm.dll")] private static partial uint waveOutOpen(out nint device, uint id, WaveFormat* format, nuint callback, nuint instance, uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("winmm.dll")] private static partial uint waveOutPrepareHeader(nint device, WaveHeader* header, uint size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("winmm.dll")] private static partial uint waveOutWrite(nint device, WaveHeader* header, uint size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("winmm.dll")] private static partial uint waveOutReset(nint device);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("winmm.dll")] private static partial uint waveOutUnprepareHeader(nint device, WaveHeader* header, uint size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("winmm.dll")] private static partial uint waveOutClose(nint device);
}
