using System.Runtime.InteropServices;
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
    private bool enabled;
    private bool disposed;

    internal ConsoleCapture(IConsoleAudioInput input, DispatcherQueue dispatcher, Action changed, Action<string> notify)
    {
        this.input = input;
        this.dispatcher = dispatcher;
        this.changed = changed;
        this.notify = notify;
        input.AvailabilityChanged += OnAvailability;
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
        ActiveCapture? existing;
        lock (gate)
        {
            enabled = false;
            existing = active;
            active = null;
        }
        existing?.Dispose();
        if (!disposed) dispatcher.TryEnqueue(() => { if (!disposed) changed(); });
    }

    private void OnAvailability(bool available) => SyncCapture(fromDispatcher: false);

    private void SyncCapture(bool fromDispatcher)
    {
        ActiveCapture? toDispose = null;
        string? warning = null;
        bool retry = false;

        lock (gate)
        {
            if (disposed) return;
            var format = enabled && input.IsAvailable ? input.Format : null;
            if (format == null)
            {
                toDispose = active;
                active = null;
            }
            else if (active != null && active.Format != format)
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
                }
                else if (!TryStartCapture(format, out active))
                {
                    enabled = false;
                    warning = L10n.Get("Console_MicFailed");
                }
            }
        }

        toDispose?.Dispose();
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
                headers[i] = (nint)header;

                if (waveInPrepareHeader(device, header, (uint)sizeof(WaveHeader)) != 0 ||
                    waveInAddBuffer(device, header, (uint)sizeof(WaveHeader)) != 0)
                {
                    return false;
                }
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
                if (device != 0)
                {
                    waveInReset(device);
                    for (int i = 0; i < BufferCount; i++)
                    {
                        if (headers[i] != 0)
                        {
                            waveInUnprepareHeader(device, (WaveHeader*)headers[i], (uint)sizeof(WaveHeader));
                            NativeMemory.Free((void*)headers[i]);
                        }
                    }
                    waveInClose(device);
                }
                else
                {
                    for (int i = 0; i < BufferCount; i++)
                    {
                        if (headers[i] != 0) NativeMemory.Free((void*)headers[i]);
                    }
                }
                stopEvent.Dispose();
                bufferEvent.Dispose();
            }
        }
    }

    public void Dispose()
    {
        ActiveCapture? existing;
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            enabled = false;
            existing = active;
            active = null;
        }
        input.AvailabilityChanged -= OnAvailability;
        existing?.Dispose();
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
                        owner.input.SendAudio(Format, new ReadOnlySpan<byte>((void*)header->Data, validBytes));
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
                    ReleaseBuffers();
                });
                return;
            }
            ReleaseBuffers();
        }

        private void ReleaseBuffers()
        {
            waveInReset(device);
            for (int i = 0; i < headers.Length; i++)
            {
                if (headers[i] != 0)
                {
                    waveInUnprepareHeader(device, (WaveHeader*)headers[i], (uint)sizeof(WaveHeader));
                    NativeMemory.Free((void*)headers[i]);
                    headers[i] = 0;
                }
            }
            waveInClose(device);
            stopEvent.Dispose();
            bufferEvent.Dispose();
        }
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
