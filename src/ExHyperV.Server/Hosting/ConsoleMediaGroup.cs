using ExHyperV.Tools;
using ExHyperV.ConsoleIpc;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Threading.Channels;
using ExHyperV.Services;

namespace ExHyperV.Server.Hosting;

[EventSource(Name = "ExHyperV-ConsoleVideo", Guid = "d72cfaac-aa0e-4f6d-82cd-e67d4cbf9609")]
internal sealed class ConsoleVideoTrace : EventSource
{
    internal static readonly ConsoleVideoTrace Log = new();
    [Event(1, Level = EventLevel.Informational)]
    public void GpuFallback(string reason) => WriteEvent(1, reason);
}

internal sealed class ConsoleMediaGroup
{
    internal string Encoding { get; }
    internal bool Regions { get; }
    private readonly IConsoleVideoSource? video;
    private readonly object gate = new();
    private readonly HashSet<ConsoleSocket> viewers = [];
    private readonly Channel<bool> wake = Channel.CreateBounded<bool>(1);
    private readonly CancellationTokenSource stop = new();
    private ConsoleFrame? pending;
    private bool refresh, closed, software, failed;
    private Task? worker;
    private ConsoleH264Encoder? encoder;
    private readonly long startedAt = Stopwatch.GetTimestamp();
    private long previous, timestamp;
    private long MediaTime() => timestamp = Math.Max(timestamp + 1, (long)Stopwatch.GetElapsedTime(startedAt).TotalMicroseconds);
    private int width, height;
    private bool idlePending, idleFull;
    private ConsoleFrameRegion idleRegion;
    private IConsoleGpuDelivery? gpu;
    private bool gpuReady;
    private ulong? activeEpoch;
    private long? activeAdapter;
    private bool cpuFallback;
    private long firstFrameDeadline;
    private long lastSkippedSequence = -1;
    private int consecutiveGpuSkips;

    internal void AwaitFirstFrame()
    {
        lock (gate)
        {
            if (closed || cpuFallback || gpu == null) return;
            // Take the current slot even when it arrived before the Available subscription.
            gpuReady = true;
            if (firstFrameDeadline == 0) firstFrameDeadline = Environment.TickCount64 + 2000;
            wake.Writer.TryWrite(true);
        }
    }
    private void GpuAvailable()
    {
        lock (gate)
        {
            if (closed || cpuFallback) return;
            QueueGpu();
        }
    }

    private void QueueGpu() { gpuReady = true; wake.Writer.TryWrite(true); }

    internal ConsoleMediaGroup(IConsoleVideoSource? video, string encoding, bool regions)
    {
        this.video = video;
        Encoding = encoding;
        Regions = regions;
        if (encoding == "h264" && ConsoleH264Encoder.HardwareAvailable && ConsoleCoreGpuSource.Wrap(video) is { } provider)
        {
            try { gpu = provider.OpenDelivery(); gpu.Available += GpuAvailable; }
            catch (Exception ex)
            {
                CoreDiagnostics.Report("ServerConsoleGpuDeliveryFailed", TraceEventType.Verbose, error: ex);
                gpu?.Dispose(); gpu = null; cpuFallback = true;
            }
        }
        if (video != null) video.FrameReceived += Frame;
    }

    internal bool Join(ConsoleSocket viewer)
    {
        bool notifyFallback, requestFrame;
        lock (gate)
        {
            viewers.Add(viewer);
            notifyFallback = failed;
            requestFrame = worker != null;
        }
        if (notifyFallback) viewer.EncodingChanged(this, "deflate");
        return requestFrame;
    }
    internal void Start() { lock (gate) if (!closed) worker ??= Task.Run(Pump); }
    internal bool Leave(ConsoleSocket viewer) { lock (gate) { viewers.Remove(viewer); return viewers.Count == 0; } }
    internal async Task Stop()
    {
        ConsoleFrame? discarded;
        Task? running;
        lock (gate) { closed = true; discarded = pending; pending = null; running = worker; }
        try
        {
            stop.Cancel();
            try { if (video != null) video.FrameReceived -= Frame; }
            finally { discarded?.Dispose(); }
        }
        finally
        {
            try { if (running != null) await running; }
            finally { if (gpu != null) { gpu.Available -= GpuAvailable; gpu.Dispose(); } encoder?.Dispose(); stop.Dispose(); }
        }
    }
    private void Frame(ConsoleFrame frame)
    {
        ConsoleFrame? discarded;
        lock (gate)
        {
            if (closed || gpu != null && !cpuFallback) return;
            discarded = QueueFrame(frame);
        }
        discarded?.Dispose();
    }
    private ConsoleFrame? QueueFrame(ConsoleFrame frame)
    {
        var discarded = pending;
        if (discarded != null) refresh = true;
        pending = frame.Retain();
        wake.Writer.TryWrite(true);
        return discarded;
    }

    internal bool Refresh()
    {
        IConsoleVideoSource? source;
        IConsoleGpuDelivery? delivery;
        bool fallback;
        lock (gate)
        {
            if (closed) return false;
            source = video;
            delivery = gpu;
            fallback = cpuFallback;
            if (delivery != null && !fallback) { refresh = true; QueueGpu(); return true; }
        }
        using var captured = source?.CaptureFrame();
        if (captured == null) return false;
        ConsoleFrame? discarded = null;
        lock (gate)
        {
            if (closed || source != video || delivery != gpu || fallback != cpuFallback) return false;
            refresh = true;
            if (pending == null || pending.Sequence <= captured.Sequence) discarded = QueueFrame(captured);
            else wake.Writer.TryWrite(true);
        }
        discarded?.Dispose();
        return true;
    }
    private async Task Pump()
    {
        var token = stop.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                int wait = idlePending ? ConsoleSocket.IdleLosslessCompensationMs : Timeout.Infinite;
                lock (gate)
                {
                    if (firstFrameDeadline != 0)
                    {
                        int remaining = (int)Math.Clamp(firstFrameDeadline - Environment.TickCount64, 0, 2000);
                        wait = wait < 0 ? remaining : Math.Min(wait, remaining);
                    }
                }
                if (wait >= 0) timeout.CancelAfter(wait);
                bool idle = false;
                try { await wake.Reader.ReadAsync(timeout.Token); }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { idle = true; }
                ConsoleSocket[] targets;
                ConsoleFrame? frame;
                bool force, takeGpu;
                lock (gate)
                {
                    if (closed) return;
                    targets = viewers.ToArray();
                    takeGpu = gpuReady; gpuReady = false;
                    frame = pending;
                    pending = null;
                    force = refresh;
                    refresh = false;
                }
                using (frame)
                {
                    if (takeGpu && !cpuFallback) EncodeGpu(targets, force);
                    else if (frame != null) Encode(frame, targets, force);
                    else if (idle && idlePending)
                    {
                        idlePending = false;
                        using var capture = video?.CaptureFrame();
                        if (capture != null) Lossless(capture, targets, idleFull || capture.Sequence != previous, true);
                        idleFull = false;
                        idleRegion = default;
                        if (targets.Any(v => v.NeedsKey)) Refresh();
                    }
                }
                bool expired = false;
                lock (gate)
                {
                    if (firstFrameDeadline != 0)
                    {
                        expired = Environment.TickCount64 >= firstFrameDeadline && viewers.Any(v => v.NeedsKey);
                        if (expired || !viewers.Any(v => v.NeedsKey)) firstFrameDeadline = 0;
                    }
                }
                if (expired && !cpuFallback && !token.IsCancellationRequested) SwitchToCpu(targets, "FirstFrameTimeout");
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("ServerConsoleMediaFault", TraceEventType.Warning, error: ex);
            ConsoleSocket[] targets;
            lock (gate) targets = viewers.ToArray();
            foreach (var viewer in targets) viewer.MediaFailed();
        }
    }

    private void EncodeGpu(ConsoleSocket[] targets, bool force)
    {
        string reason = "InvalidFrameSize";
        try
        {
            using var frame = gpu!.TakeLatest();
            if (frame == null)
            {
                if (force) lock (gate) refresh = true;
                return;
            }
            if (ConsolePayload.IsDesktopSize(frame.Width, frame.Height))
            {
                if (width != frame.Width || height != frame.Height || activeAdapter != frame.AdapterLuid)
                { encoder?.Dispose(); encoder = null; width = frame.Width; height = frame.Height; }
                activeAdapter = frame.AdapterLuid;
                encoder ??= ConsoleH264Encoder.TryCreate(width, height, true, out _, frame.AdapterLuid);
                reason = encoder?.IsHardware == true ? "EncodeFailed" : "HardwareEncoderUnavailable";
                bool changed = activeEpoch != frame.Epoch;
                if (encoder?.IsHardware == true && encoder.EncodePacket([], 0, MediaTime(), force || changed || targets.Any(v => v.NeedsKey),
                    frame, out var annexB, out bool key))
                {
                    using (annexB)
                    {
                        if (annexB == null)
                        {
                            if (lastSkippedSequence == frame.Sequence) consecutiveGpuSkips++;
                            else { lastSkippedSequence = frame.Sequence; consecutiveGpuSkips = 1; }
                            lock (gate)
                            {
                                if (force) refresh = true;
                                if (!closed && !cpuFallback && (force || targets.Any(v => v.NeedsKey)) && consecutiveGpuSkips <= 8)
                                {
                                    gpuReady = true;
                                    wake.Writer.TryWrite(true);
                                }
                            }
                            return;
                        }
                        consecutiveGpuSkips = 0;
                        lastSkippedSequence = -1;
                        using var packet = ConsoleWire.H264(annexB.Bytes, frame.Sequence, timestamp, width, height, key, true);
                        foreach (var viewer in targets)
                        {
                            if (changed) viewer.Transport(this, "GpuShared", frame.Epoch);
                            viewer.Offer(this, packet, frame.Sequence, key, true);
                        }
                        previous = frame.Sequence;
                        activeEpoch = frame.Epoch;
                        idlePending = idleFull = true;
                    }
                    return;
                }
                if (encoder?.IsHardware == true) reason = encoder.VideoProcessorStatus;
            }
        }
        catch (Exception ex) { reason = ex.GetType().Name; }
        SwitchToCpu(targets, reason);
    }

    private void SwitchToCpu(ConsoleSocket[] targets, string reason)
    {
        ConsoleVideoTrace.Log.GpuFallback(reason);
        lock (gate) { cpuFallback = true; refresh = true; firstFrameDeadline = 0; }
        encoder?.Dispose(); encoder = null;
        ulong epoch = gpu!.RequestCpu();
        foreach (var viewer in targets) viewer.Transport(this, "CpuShared", epoch);
        activeEpoch = epoch;
        Refresh();
    }

    private void Encode(ConsoleFrame frame, ConsoleSocket[] targets, bool force)
    {
        force |= frame.Width != width || frame.Height != height || frame.BaseSequence != previous;
        width = frame.Width; height = frame.Height; previous = frame.Sequence;
        if (Encoding == "h264" && !failed && width >= 64 && height >= 64 && ((width | height) & 1) == 0)
        {
            if (encoder != null && (encoder.Width != width || encoder.Height != height)) { encoder.Dispose(); encoder = null; }
            encoder ??= ConsoleH264Encoder.TryCreate(width, height, !software);
            bool needKey = force || targets.Any(v => v.NeedsKey);
            MediaTime();
            ConsolePacket? bytes = null;
            bool key = false;
            bool ok = encoder != null && encoder.EncodePacket(frame.Pixels, frame.Stride, timestamp, needKey, null, out bytes, out key);
            if (!ok && encoder?.IsHardware == true)
            {
                encoder.Dispose();
                software = true;
                encoder = ConsoleH264Encoder.TryCreate(width, height, false);
                ok = encoder != null && encoder.EncodePacket(frame.Pixels, frame.Stride, timestamp, true, null, out bytes, out key);
                force = true;
            }
            using var output = bytes;
            if (ok && bytes != null)
            {
                using var packet = ConsoleWire.H264(bytes.Bytes, frame.Sequence, timestamp, width, height, key, encoder!.IsHardware);
                foreach (var viewer in targets) viewer.Offer(this, packet, frame.Sequence, key, true);
                if (idlePending || force || frame.HasFullDamage || frame.Damage.IsEmpty) idleFull = true;
                idleRegion = frame.Damage;
                idlePending = true;
                return;
            }
            if (ok)
            {
                if (force)
                {
                    lock (gate)
                    {
                        refresh = true;
                        if (!closed && pending != null) wake.Writer.TryWrite(true);
                    }
                }
                return;
            }
            lock (gate) failed = true;
            encoder?.Dispose(); encoder = null;
            foreach (var viewer in targets) viewer.EncodingChanged(this, "deflate");
            force = true;
        }
        idlePending = false;
        Lossless(frame, targets, force, false);
    }

    private void Lossless(ConsoleFrame frame, ConsoleSocket[] targets, bool force, bool idle)
    {
        ConsolePacket? full = null, delta = null;
        try
        {
            foreach (var viewer in targets)
            {
                if (idle && viewer.NeedsKey) continue;
                bool complete = force || frame.HasFullDamage || !viewer.CanApply(this, idle ? frame.Sequence : frame.BaseSequence, idle)
                    || idle && (idleRegion.IsEmpty || (long)idleRegion.Width * idleRegion.Height * 100 >= (long)frame.Width * frame.Height * 65);
                var packet = complete ? full ??= Build(true) : delta ??= Build(false);
                viewer.Offer(this, packet, frame.Sequence, complete, false, idle);
            }
        }
        finally { full?.Dispose(); delta?.Dispose(); }
        ConsolePacket Build(bool complete) => Regions && !idle && (Encoding == "bgra" || !complete && (frame.DirtyRegions.Count > 1 || frame.MoveRegions.Count > 0)) ? ConsoleWire.Regions(frame, complete)
            : ConsoleWire.Video(frame, idle || Encoding == "h264" ? "deflate" : Encoding,
                frame.BaseSequence, frame.Width, frame.Height, complete, idle && !complete ? idleRegion : null);
    }
}
