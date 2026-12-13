using System.Diagnostics;
using System.Runtime.InteropServices;
using ExHyperV.App.Diagnostics;
using ExHyperV.App.Localization;
using ExHyperV.Services;
using Microsoft.UI.Dispatching;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal sealed unsafe partial class ConsoleCapture : IDisposable
{
    private const int BufferCount = 4;
    private const int MaxAudioPacketBytes = 1024 * 1024;
    private const uint WaveMapper = uint.MaxValue;
    private const uint CallbackEvent = 0x00050000;
    private const uint WhdrDone = 0x00000001;

    private readonly IConsoleAudioInput input;
    private readonly DispatcherQueue dispatcher;
    private readonly Action changed;
    private readonly Action<string> notify;
    private readonly Lock gate = new();

    private ActiveCapture? active;
    private SilencePump? silence;
    private bool enabled;
    private bool disposed;

    internal ConsoleCapture(IConsoleAudioInput input, DispatcherQueue dispatcher, Action changed, Action<string> notify, bool initialEnabled = false)
    {
        this.input = input;
        this.dispatcher = dispatcher;
        this.changed = changed;
        this.notify = notify;
        enabled = initialEnabled && waveInGetNumDevs() > 0;
        input.AvailabilityChanged += OnAvailability;
        if (input.IsAvailable) SyncCapture(fromDispatcher: false);
    }

    internal bool IsEnabled
    {
        get { lock (gate) return enabled && !disposed; }
    }

    internal bool IsAvailable => !disposed && input.IsAvailable && input.Format != null;

    internal bool IsCapturing
    {
        get { lock (gate) return active != null && !disposed; }
    }

    internal void SetEnabled(bool value)
    {
        if (!value)
        {
            Stop();
            return;
        }

        if (waveInGetNumDevs() == 0)
        {
            notify(L10n.Get("Console_MicUnavailable"));
            changed();
            return;
        }

        lock (gate)
        {
            if (disposed || enabled) return;
            enabled = true;
        }
        SyncCapture(fromDispatcher: true);
    }

    internal void Stop()
    {
        lock (gate)
        {
            if (disposed) return;
            enabled = false;
        }
        SyncCapture(fromDispatcher: false);
    }

    private void OnAvailability(bool available)
    {
        var fmt = available ? input.Format : null;
        AppDiagnostics.Write("AudioInput", "AvailabilityChanged",
            $"available={available} enabled={IsEnabled} fmt={(fmt == null ? "none" : $"{fmt.SampleRate}/{fmt.Channels}/{fmt.SampleFormat}")}");
        SyncCapture(fromDispatcher: false);
    }

    private void SyncCapture(bool fromDispatcher)
    {
        ActiveCapture? toDispose = null;
        SilencePump? silenceToDispose = null;
        string? warning = null;
        bool retry = false;

        lock (gate)
        {
            if (disposed) return;
            var channelFormat = input.IsAvailable ? input.Format : null;
            var liveFormat = enabled ? channelFormat : null;
            if (liveFormat == null)
            {
                toDispose = active;
                active = null;
            }
            else if (active != null && active.Format != liveFormat)
            {
                toDispose = active;
                active = null;
                retry = true;
            }
            else if (active == null)
            {
                if (waveInGetNumDevs() == 0)
                {
                    enabled = false;
                    warning = L10n.Get("Console_MicUnavailable");
                    AppDiagnostics.Write("AudioInput", "CaptureFailed", "reason=NoWaveInDevice");
                }
                else if (!TryStartCapture(liveFormat, out active))
                {
                    enabled = false;
                    warning = L10n.Get("Console_MicFailed");
                    AppDiagnostics.Write("AudioInput", "CaptureFailed",
                        $"reason=WaveInOpenFailed fmt={liveFormat.SampleRate}/{liveFormat.Channels}/{liveFormat.SampleFormat}");
                }
                else
                {
                    silence?.SignalStop();
                    AppDiagnostics.Write("AudioInput", "CaptureStarted",
                        $"fmt={liveFormat.SampleRate}/{liveFormat.Channels}/{liveFormat.SampleFormat}");
                }
            }

            // While the guest audio engine has audin open and the host mic is muted,
            // feed silent PCM frames without opening the host microphone so Media Foundation /
            // WASAPI capture clocks (such as Windows Sound Recorder) never stall at 00:00:00.00.
            var silenceFormat = !retry && active == null ? channelFormat : null;
            if (silenceFormat == null)
            {
                silenceToDispose = silence;
                silence = null;
            }
            else if (silence != null && silence.Format != silenceFormat)
            {
                silenceToDispose = silence;
                silence = null;
                retry = true;
            }
            else if (silence == null && TryStartSilence(silenceFormat, out silence))
            {
                AppDiagnostics.Write("AudioInput", "SilenceStarted",
                    $"fmt={silenceFormat.SampleRate}/{silenceFormat.Channels}/{silenceFormat.SampleFormat}");
            }
        }

        toDispose?.Dispose();
        silenceToDispose?.Dispose();
        if (retry)
        {
            SyncCapture(fromDispatcher);
            return;
        }
        if (warning != null)
        {
            if (fromDispatcher) notify(warning);
            else dispatcher.TryEnqueue(() => { if (!disposed) notify(warning); });
        }
        if (fromDispatcher) changed();
        else if (!disposed) dispatcher.TryEnqueue(() => { if (!disposed) changed(); });
    }

    private bool TryStartSilence(ConsoleAudioFormat format, out SilencePump? started)
    {
        started = null;
        int sampleBytes = format.SampleFormat == ConsoleAudioSampleFormat.Float32LittleEndian ? 4 : 2;
        int align = format.Channels * sampleBytes;
        int framesPerBuffer = Math.Max(160, format.SampleRate / 50);
        int bufferBytes = Math.Min(MaxAudioPacketBytes, framesPerBuffer * align);
        bufferBytes -= bufferBytes % align;
        if (bufferBytes <= 0) return false;
        int intervalMs = Math.Max(10, (int)Math.Round(framesPerBuffer * 1000.0 / format.SampleRate));
        var pump = new SilencePump(input, format, bufferBytes, intervalMs);
        pump.StartThread();
        started = pump;
        return true;
    }

    private bool TryStartCapture(ConsoleAudioFormat format, out ActiveCapture? started)
    {
        started = null;
        int sampleBytes = format.SampleFormat == ConsoleAudioSampleFormat.Float32LittleEndian ? 4 : 2;
        int align = format.Channels * sampleBytes;
        int framesPerBuffer = Math.Max(160, format.SampleRate / 50);
        int bufferBytes = Math.Min(MaxAudioPacketBytes, framesPerBuffer * align);
        bufferBytes -= bufferBytes % align;
        if (bufferBytes <= 0) return false;

        var bufferEvent = new AutoResetEvent(false);
        var stopEvent = new ManualResetEventSlim(false);
        nint device = 0;
        var headers = new nint[BufferCount];

        try
        {
            var descriptor = new WaveFormat
            {
                Tag = (ushort)(format.SampleFormat == ConsoleAudioSampleFormat.Float32LittleEndian ? 3 : 1),
                Channels = (ushort)format.Channels,
                Rate = (uint)format.SampleRate,
                BytesPerSecond = (uint)(format.SampleRate * align),
                Alignment = (ushort)align,
                Bits = (ushort)(sampleBytes * 8),
                ExtraSize = 0
            };

            if (waveInOpen(out device, WaveMapper, &descriptor,
                (nuint)bufferEvent.SafeWaitHandle.DangerousGetHandle(), 0, CallbackEvent) != 0 || device == 0)
            {
                return false;
            }

            for (int i = 0; i < BufferCount; i++)
            {
                var header = (WaveHeader*)NativeMemory.AllocZeroed((nuint)sizeof(WaveHeader) + (nuint)bufferBytes);
                header->Data = (nint)(header + 1);
                header->Length = (uint)bufferBytes;
                if (waveInPrepareHeader(device, header, (uint)sizeof(WaveHeader)) != 0)
                {
                    NativeMemory.Free(header);
                    return false;
                }
                headers[i] = (nint)header;

                if (waveInAddBuffer(device, header, (uint)sizeof(WaveHeader)) != 0) return false;
            }

            if (waveInStart(device) != 0) return false;

            var instance = new ActiveCapture(this, format, align, device, headers, bufferEvent, stopEvent);
            instance.StartThread();
            started = instance;
            return true;
        }
        finally
        {
            if (started == null)
            {
                ReleaseBuffers(device, headers, bufferEvent, stopEvent);
            }
        }
    }

    public void Dispose()
    {
        ActiveCapture? existing;
        SilencePump? existingSilence;
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            enabled = false;
            existing = active;
            active = null;
            existingSilence = silence;
            silence = null;
        }
        input.AvailabilityChanged -= OnAvailability;
        existing?.Dispose();
        existingSilence?.Dispose();
    }

    private sealed class SilencePump(IConsoleAudioInput input, ConsoleAudioFormat format, int bufferBytes, int intervalMs) : IDisposable
    {
        internal readonly ConsoleAudioFormat Format = format;
        private readonly ManualResetEventSlim stopEvent = new(false);
        private Thread? worker;
        private int disposedFlag;

        internal void SignalStop()
        {
            if (Volatile.Read(ref disposedFlag) == 0)
                try { stopEvent.Set(); } catch (ObjectDisposedException) { }
        }

        internal void StartThread()
        {
            worker = new Thread(RunLoop)
            {
                IsBackground = true,
                Name = "ExHyperV Console Mic Silence"
            };
            worker.Start();
        }

        private void RunLoop()
        {
            byte[] zeros = new byte[bufferBytes];
            long nextTick = Stopwatch.GetTimestamp();
            long stepTicks = Math.Max(1L, Stopwatch.Frequency * intervalMs / 1000);
            while (Volatile.Read(ref disposedFlag) == 0 && !stopEvent.IsSet)
            {
                if (!input.IsAvailable || input.Format != Format) break;
                input.SendAudio(Format, zeros);
                nextTick += stepTicks;
                long now = Stopwatch.GetTimestamp();
                if (now > nextTick + stepTicks * 4) nextTick = now + stepTicks;
                if (now < nextTick)
                {
                    int waitMs = (int)Math.Clamp((nextTick - now) * 1000 / Stopwatch.Frequency, 1, intervalMs);
                    try { if (stopEvent.Wait(waitMs)) break; }
                    catch (ObjectDisposedException) { break; }
                }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposedFlag, 1) != 0) return;
            try { stopEvent.Set(); } catch (ObjectDisposedException) { }
            var thread = worker;
            if (thread != null && thread != Thread.CurrentThread)
            {
                if (!thread.Join(1000))
                {
                    _ = Task.Run(() =>
                    {
                        thread.Join();
                        stopEvent.Dispose();
                    });
                    return;
                }
            }
            stopEvent.Dispose();
        }
    }

    private sealed class ActiveCapture : IDisposable
    {
        private readonly ConsoleCapture owner;
        internal readonly ConsoleAudioFormat Format;
        private readonly int alignment;
        private readonly nint device;
        private readonly nint[] headers;
        private readonly AutoResetEvent bufferEvent;
        private readonly ManualResetEventSlim stopEvent;
        private Thread? worker;
        private int disposedFlag;

        internal ActiveCapture(ConsoleCapture owner, ConsoleAudioFormat format, int alignment, nint device,
            nint[] headers, AutoResetEvent bufferEvent, ManualResetEventSlim stopEvent)
        {
            this.owner = owner;
            Format = format;
            this.alignment = alignment;
            this.device = device;
            this.headers = headers;
            this.bufferEvent = bufferEvent;
            this.stopEvent = stopEvent;
        }

        internal void StartThread()
        {
            worker = new Thread(RunLoop)
            {
                IsBackground = true,
                Name = "ExHyperV Console Mic"
            };
            worker.Start();
        }

        private void RunLoop()
        {
            bool loggedFirst = false;
            WaitHandle[] handles = [stopEvent.WaitHandle, bufferEvent];
            while (!stopEvent.IsSet)
            {
                int index = WaitHandle.WaitAny(handles);
                if (index == 0 || stopEvent.IsSet) break;

                for (int i = 0; i < headers.Length && !stopEvent.IsSet; i++)
                {
                    var header = (WaveHeader*)headers[i];
                    if (header == null || (header->Flags & WhdrDone) == 0) continue;

                    int recorded = (int)header->Recorded;
                    int validBytes = recorded - (recorded % alignment);
                    if (validBytes > 0 && owner.input.IsAvailable && owner.input.Format == Format)
                    {
                        bool sent = owner.input.SendAudio(Format, new ReadOnlySpan<byte>((void*)header->Data, validBytes));
                        if (!loggedFirst)
                        {
                            loggedFirst = true;
                            AppDiagnostics.Write("AudioInput", "FirstPacketSent", $"bytes={validBytes} sent={sent}");
                        }
                    }

                    header->Recorded = 0;
                    if (!stopEvent.IsSet)
                    {
                        if (waveInAddBuffer(device, header, (uint)sizeof(WaveHeader)) != 0)
                        {
                            owner.dispatcher.TryEnqueue(() =>
                            {
                                owner.Stop();
                                if (!owner.disposed) owner.notify(L10n.Get("Console_MicFailed"));
                            });
                            return;
                        }
                    }
                }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposedFlag, 1) != 0) return;
            stopEvent.Set();
            var thread = worker!;
            if (thread == Thread.CurrentThread || !thread.Join(2000))
            {
                // SendAudio may still be using a span over a native buffer.
                _ = Task.Run(() =>
                {
                    thread.Join();
                    ReleaseBuffers(device, headers, bufferEvent, stopEvent);
                });
                return;
            }
            ReleaseBuffers(device, headers, bufferEvent, stopEvent);
        }
    }

    private static void ReleaseBuffers(nint device, nint[] headers, AutoResetEvent bufferEvent, ManualResetEventSlim stopEvent)
    {
        stopEvent.Dispose();
        if (device == 0)
        {
            bufferEvent.Dispose();
            return;
        }

        ConsoleWaveBuffers.FinishCleanup(() =>
        {
            _ = waveInReset(device);
            bool allReleased = true;
            for (int i = 0; i < headers.Length; i++)
            {
                if (headers[i] == 0) continue;
                uint result = waveInUnprepareHeader(device, (WaveHeader*)headers[i], (uint)sizeof(WaveHeader));
                allReleased &= ConsoleWaveBuffers.TryReleaseHeader(ref headers[i], result);
            }
            if (!allReleased || !ConsoleWaveBuffers.DriverReleased(waveInClose(device))) return false;
            // WinMM can still signal the callback event until the device closes.
            bufferEvent.Dispose();
            return true;
        });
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
    [LibraryImport("winmm.dll")] private static partial uint waveInGetNumDevs();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("winmm.dll")] private static partial uint waveInOpen(out nint device, uint id, WaveFormat* format, nuint callback, nuint instance, uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("winmm.dll")] private static partial uint waveInPrepareHeader(nint device, WaveHeader* header, uint size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("winmm.dll")] private static partial uint waveInAddBuffer(nint device, WaveHeader* header, uint size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("winmm.dll")] private static partial uint waveInStart(nint device);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("winmm.dll")] private static partial uint waveInReset(nint device);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("winmm.dll")] private static partial uint waveInUnprepareHeader(nint device, WaveHeader* header, uint size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("winmm.dll")] private static partial uint waveInClose(nint device);
}
