using System.Diagnostics;
using ExHyperV.Tools;
using ExHyperV.Services;

namespace ExHyperV.ConsoleIpc;

internal sealed partial class ConsoleIpcSession
{
    public IReadOnlyList<ConsoleDisplayMode> GetModes() => access.Modes;

    public ConsoleDisplayModeResult SetMode(string id) => SetModeAsync(id).GetAwaiter().GetResult();

    internal Task<ConsoleDisplayModeResult> SetModeAsync(string id) => ChangeModeAsync(id, IpcMessage.SetMode);

    internal Task<ConsoleDisplayModeResult> SetResolutionAsync(string id) => ChangeModeAsync(id, IpcMessage.SetResolution);

    internal bool CanDynamicDisplay
    {
        get
        {
            lock (gate)
                return state == ConsoleConnectionState.Connected && !stopping && !SessionGrant.IsCancellationRequested &&
                    pipe is { Closed: false } && (pipe.Features & ConsoleIpcWire.DynamicDisplay) != 0 &&
                    control.CanView && Has(ConsoleCapabilities.DisplayResize);
        }
    }

    internal async Task<ConsoleDisplayModeResult> ResizeDisplayAsync(int width, int height, uint desktopScale = 0, bool dynamic = true)
    {
        bool dpiOnly = width == 0 && height == 0 && desktopScale >= 100;
        bool validSize = width is >= 640 and <= 8192 && height is >= 480 and <= 8192 &&
            ((width | height) & 1) == 0 && (ulong)width * (ulong)height * 4 <= 64UL * 1024 * 1024 - 64;
        if ((desktopScale != 0 && desktopScale is < 100 or > 500) || (!dpiOnly && !validSize))
            return new(false, null);

        ConsoleIpcChannel channel;
        ulong generation;
        lock (gate)
        {
            if (!CanWrite(ConsoleCapabilities.DisplayResize) || pipe == null ||
                (pipe.Features & ConsoleIpcWire.DynamicDisplay) == 0) return new(false, null);
            channel = pipe;
            generation = control.Generation;
        }
        using var r = await channel.Call(IpcMessage.ResizeDisplay, session, w =>
        {
            w.Write(generation);
            w.Write(width);
            w.Write(height);
            w.Write(desktopScale);
            w.Write(dynamic ? 1u : 0u);
        }).ConfigureAwait(false);
        return new(r.Flag(), r.Flag() ? ConsoleIpcClient.ReadMode(r) : null);
    }

    internal bool CanSetResolution
    {
        get
        {
            lock (gate)
                return pipe is { Closed: false } && control.CanView &&
                    CanWrite(ConsoleCapabilities.Input) && CanWrite(ConsoleCapabilities.DisplayResize);
        }
    }

    private async Task<ConsoleDisplayModeResult> ChangeModeAsync(string id, IpcMessage operation)
    {
        ConsoleIpcChannel channel;
        ulong generation;
        lock (gate)
        {
            if (!CanWrite(ConsoleCapabilities.DisplayResize) || !access.Modes.Any(m => m.Id == id)) return new(false, null);
            channel = pipe!;
            generation = control.Generation;
        }
        if (operation == IpcMessage.SetResolution && (channel.Features & 8) == 0) return new(false, null);
        using var r = await channel.Call(operation, session, w => { w.Write(generation); w.Text(id); }).ConfigureAwait(false);
        return new(r.Flag(), r.Flag() ? ConsoleIpcClient.ReadMode(r) : null);
    }

    private bool CanWrite(ConsoleCapabilities cap) => state == ConsoleConnectionState.Connected && !stopping &&
        !SessionGrant.IsCancellationRequested && control.HasControl && Has(cap);

    private bool InputMessage(IpcMessage type, Action<BinaryWriter>? payload = null)
    {
        lock (gate)
        {
            if (!CanWrite(ConsoleCapabilities.Input)) return false;
            ulong generation = control.Generation, sequence = checked(++inputSequence);
            void Write(BinaryWriter w) { w.Write(generation); w.Write(sequence); payload?.Invoke(w); }
            if ((pipe!.Features & ConsoleIpcWire.DirectInput) == 0) return Queue(type, Write);
            if (directInput?.Generation != generation) return false;
            using var body = new MemoryStream();
            using var writer = new BinaryWriter(body);
            Write(writer);
            try
            {
                if (directInput.Input(type, body.GetBuffer().AsSpan(0, (int)body.Length))) return true;
            }
            catch (IOException) { }
            // Never silently drop a key-up or forward it over the control pipe.
            pipe.Dispose();
            return false;
        }
    }

    public bool SendKey(ushort scanCode, bool extended, bool down) => InputMessage(IpcMessage.InputKey,
        w => { w.Write(scanCode); w.Write(extended); w.Write(down); });
    public bool SendKeys(IReadOnlyList<ConsoleKeyEvent> events) => events.Count is > 0 and <= 1024 &&
        InputMessage(IpcMessage.InputKeys, w =>
        {
            w.Write(events.Count);
            foreach (var key in events) { w.Write(key.ScanCode); w.Write(key.Extended); w.Write(key.Down); }
        });
    public bool SendPause() => InputMessage(IpcMessage.InputPause);
    public bool SendUnicodeKey(ushort unicodeCode, bool down) => false;
    public bool ReleaseAllInputs() => InputMessage(IpcMessage.ReleaseAllInputs);
    public bool SynchronizeKeyboard(ConsoleKeyboardToggleState flags) => InputMessage(IpcMessage.InputSyncLocks, w => w.Write((uint)flags));
    public bool SendPointer(ushort x, ushort y, ConsolePointerButton button = ConsolePointerButton.None, bool down = false, short wheel = 0, short horizontalWheel = 0) =>
        horizontalWheel == 0 && button is ConsolePointerButton.None or ConsolePointerButton.Left or ConsolePointerButton.Right or ConsolePointerButton.Middle &&
        InputMessage(IpcMessage.InputPointer, w => { w.Write(x); w.Write(y); w.Write((int)button); w.Write(down); w.Write(wheel); });
    public bool SendClick(ushort x, ushort y, ConsolePointerButton button = ConsolePointerButton.Left, short horizontalWheel = 0)
    {
        if (horizontalWheel != 0 || button == ConsolePointerButton.None) return false;
        lock (gate) return SendPointer(x, y, button, true) && SendPointer(x, y, button, false);
    }

    public ConsoleClipboardProviderInfo ProviderInfo { get; private set; }
    bool IConsoleClipboard.IsAvailable => ProviderInfo.IsReady;
    public event Action<bool>? ClipboardAvailabilityChanged;
    public event Action<ConsoleClipboardData>? ClipboardReceived;
    public bool SetClipboard(ConsoleClipboardData clipboard)
    {
        lock (gate)
        {
            if (!CanWrite(ConsoleCapabilities.Clipboard) || !ProviderInfo.IsReady || !ProviderInfo.CanWrite) return false;
            if (clipboard.Formats.Any(f => f.Id == 17 || f.Name == "Rich Text Format"))
            {
                CoreDiagnostics.Report("ConsoleIpcClipboardFormatDropped", TraceEventType.Verbose);
                clipboard = new(clipboard.Formats.Where(f => f.Id != 17 && f.Name != "Rich Text Format").ToArray());
                if (clipboard.Formats.Count == 0) return false;
            }
            if (extendedClipboardReady) return SetExtendedClipboardLocked(clipboard);
            if (clipboard.Formats.Count > 256 || clipboard.Formats.Sum(f => (long)f.Data.Length + 12 + ConsoleIpcWire.Utf8.GetByteCount(f.Name ?? "")) > ConsoleIpcWire.Limit - 64) return false;
            ulong generation = control.Generation;
            return Queue(IpcMessage.SetClipboard, w =>
            {
                w.Write(generation); w.Write(clipboard.Formats.Count);
                foreach (var f in clipboard.Formats) { w.Write(f.Id); w.Text(f.Name); w.Write(f.Data.Length); w.Write(f.Data.Span); }
            });
        }
    }

    private volatile bool inputAvailable, outputAvailable;
    private sealed record MicrophonePacket(ulong Generation, ConsoleAudioFormat Format, byte[] Samples);
    private readonly Queue<MicrophonePacket> microphonePackets = [];
    private int microphoneBytes;
    private bool microphoneWriter;
    public ConsoleAudioFormat? Format { get; private set; }
    bool IConsoleAudioInput.IsAvailable => inputAvailable;
    bool IConsoleAudioOutput.IsAvailable => outputAvailable;
    private event Action<bool>? OutputAvailability, InputAvailability;
    event Action<bool>? IConsoleAudioOutput.AvailabilityChanged { add => OutputAvailability += value; remove => OutputAvailability -= value; }
    event Action<bool>? IConsoleAudioInput.AvailabilityChanged { add => InputAvailability += value; remove => InputAvailability -= value; }
    public event Action<ConsoleAudioPacket>? AudioReceived;
    public bool SendAudio(ConsoleAudioFormat format, ReadOnlySpan<byte> samples)
    {
        lock (gate)
        {
            if (!CanWrite(ConsoleCapabilities.AudioInput) || !inputAvailable || format != Format || samples.Length > 1 << 20 ||
                samples.Length % (format.Channels * (format.SampleFormat == ConsoleAudioSampleFormat.Signed16LittleEndian ? 2 : 4)) != 0) return false;
            if (pipe == null || pipe.Closed || stopping) return false;
            if (samples.IsEmpty) return true;
            if ((pipe.Features & ConsoleIpcWire.DirectMicrophone) != 0)
            {
                if (directMicrophone?.Generation != control.Generation) return false;
                try { return directMicrophone.Microphone(format, samples); }
                catch (IOException) { pipe.Dispose(); return false; }
            }
            while (microphonePackets.Count >= 16 || microphoneBytes + samples.Length > 1 << 20)
                microphoneBytes -= microphonePackets.Dequeue().Samples.Length;
            microphonePackets.Enqueue(new(control.Generation, format, samples.ToArray()));
            microphoneBytes += samples.Length;
            if (!microphoneWriter)
            {
                microphoneWriter = true;
                _ = Task.Run(WriteMicrophone);
            }
            return true;
        }
    }

    private async Task WriteMicrophone()
    {
        var batch = new List<MicrophonePacket>();
        while (true)
        {
            ConsoleIpcChannel channel;
            ulong id;
            int bytes = 0;
            lock (gate)
            {
                batch.Clear();
                if (pipe == null || pipe.Closed || !CanWrite(ConsoleCapabilities.AudioInput) || !inputAvailable)
                {
                    microphonePackets.Clear();
                    microphoneBytes = 0;
                }
                while (microphonePackets.TryPeek(out var next))
                {
                    if (next.Generation != control.Generation || next.Format != Format)
                    {
                        microphoneBytes -= microphonePackets.Dequeue().Samples.Length;
                        continue;
                    }
                    if (bytes != 0 && bytes + next.Samples.Length > 32768) break;
                    batch.Add(microphonePackets.Dequeue());
                    microphoneBytes -= next.Samples.Length;
                    bytes += next.Samples.Length;
                }
                if (batch.Count == 0) { microphoneWriter = false; return; }
                channel = pipe!; id = session;
            }
            try
            {
                var first = batch[0];
                await channel.Notify(IpcMessage.AudioInput, id, w =>
                {
                    w.Write(first.Generation); w.Write(first.Format.SampleRate); w.Write(first.Format.Channels);
                    w.Write((int)first.Format.SampleFormat); w.Write(bytes);
                    foreach (var packet in batch) w.Write(packet.Samples);
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (ex is not OperationCanceledException) CoreDiagnostics.Report("ConsoleIpcAudioSendFailed", TraceEventType.Verbose, error: ex);
                channel.Dispose();
            }
        }
    }

    private static ConsoleAudioFormat ReadFormat(IpcReader r)
    {
        var format = new ConsoleAudioFormat(r.ReadInt32(), r.ReadInt32(), (ConsoleAudioSampleFormat)r.ReadInt32());
        return ConsolePayload.IsSupportedAudioFormat(format)
            ? format : throw new IpcFailure(IpcFailure.Incompatible);
    }

    private void ChannelPush(IpcMessage type, IpcReader r)
    {
        if (!control.CanView) return;
        switch (type)
        {
            case IpcMessage.CursorShape when Video != null:
                ConsoleCursor? cursor = null;
                if (r.Flag())
                {
                    int width = r.Count(512), height = r.Count(512), x = r.ReadInt32(), y = r.ReadInt32();
                    if (x < 0 || x >= width || y < 0 || y >= height) throw new IpcFailure(IpcFailure.Incompatible);
                    cursor = new(width, height, x, y, r.Bytes(width * height * 4));
                }
                Raise(CursorChanged, cursor);
                break;
            case IpcMessage.CursorState when Video != null:
                CursorState = new(r.ReadInt32(), r.ReadInt32(), r.Flag(), r.Flag(), (ConsoleCoordinateSpace)r.ReadInt32(), r.ReadUInt64());
                Raise(CursorStateChanged, CursorState);
                break;
            case IpcMessage.ClipboardAvailability when Clipboard != null:
                var info = new ConsoleClipboardProviderInfo(r.String(), r.Id(), r.String(), r.Flag(), r.Flag(), r.Flag());
                if (info.VmId != options.VmId || access.Guest != null && info.GuestSessionId != access.Guest)
                    throw new IpcFailure(IpcFailure.Denied);
                lock (gate)
                {
                    ProviderInfo = info;
                    if (!info.IsReady) ClearExtendedClipboardStateLocked();
                }
                Raise(ClipboardAvailabilityChanged, info.IsReady);
                break;
            case >= IpcMessage.ClipboardCapabilityChanged and <= IpcMessage.ClipboardPasteAck:
                ExtendedClipboardPush(type, r);
                break;
            case IpcMessage.ClipboardData when Clipboard != null && ProviderInfo is { IsReady: true, CanRead: true }:
                var formats = new ConsoleClipboardFormat[r.Count(256)];
                for (int i = 0; i < formats.Length; i++) formats[i] = new(r.ReadUInt32(), r.Text(), r.Bytes(r.Count(ConsoleIpcWire.Limit)));
                Raise(ClipboardReceived, new(formats));
                break;
            case IpcMessage.AudioAvailability:
                bool input = r.Flag(), available = r.Flag();
                if (input)
                {
                    Format = available ? ReadFormat(r) : null;
                    inputAvailable = available && AudioInput != null;
                    Raise(InputAvailability, inputAvailable);
                }
                else
                {
                    lock (gate)
                    {
                        outputAvailable = available && AudioOutput != null;
                        if (!outputAvailable) StopDirectSpeakers();
                    }
                    Raise(OutputAvailability, outputAvailable);
                }
                break;
            case IpcMessage.AudioOutput when outputAvailable:
                var format = ReadFormat(r);
                long sequence = r.ReadInt64(), ticks = r.ReadInt64();
                Raise(AudioReceived, new(format, r.Bytes(r.Count(1 << 20)), sequence, TimeSpan.FromTicks(ticks)));
                break;
            default: throw new IpcFailure(IpcFailure.Incompatible);
        }
    }
}
