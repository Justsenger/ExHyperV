using ExHyperV.ConsoleIpc;
using ExHyperV.Services;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal sealed unsafe partial class ConsoleSwapChainRenderer
{
    private const uint KeyedMutexAcquireTimeoutMs = 100;
    private long adapterLuid;
    private ulong sharedEpoch;
    private long sharedSequence;
    private readonly ExHyperV.ConsoleIpc.ConsoleGpuReadFence readFence = new();
    private readonly Dictionary<int, (nint Texture, nint Mutex)> sharedSlots = [];
    private nint blankProbeTexture;

    private const int LateReadHardTimeoutMs = 30000;
    private const int LateReadNoFenceDelayMs = 5000;
    private ConsoleGpuReadFence.PendingReadTracker? pendingFence;
    private IConsoleGpuLeaseToken? pendingLease;
    private RegisteredWaitHandle? pendingWait;
    private Timer? pendingFallbackTimer;
    private nint pendingTexture, pendingDevice;
    private int stalledResourcesReleased;
    internal bool HasPendingLateRead => pendingWait != null || pendingFence != null || pendingFallbackTimer != null;

    internal int LastSharedPresentHr { get; private set; }

    private void WatchLateRead(ConsoleGpuFrame frame)
    {
        var fence = readFence.DetachPendingFence();
        pendingLease = frame.DetachLeaseCompletion();
        pendingTexture = sharedSlots[frame.Slot].Texture;
        pendingDevice = device;
        ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(pendingTexture, 1))(pendingTexture);
        ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(pendingDevice, 1))(pendingDevice);
        long start = Environment.TickCount64, sequence = frame.Sequence;
        ulong epoch = frame.Epoch;
        if (fence == null)
        {
            log("GpuLateReadNoFenceFallback", $"delayMs={LateReadNoFenceDelayMs} epoch={epoch} seq={sequence}");
            pendingFallbackTimer = new Timer(_ => OnLateReadFallbackTimer(start, epoch, sequence),
                null, LateReadNoFenceDelayMs, Timeout.Infinite);
            return;
        }
        pendingFence = fence;
        long deadline = start + LateReadHardTimeoutMs;
        ArmLateReadWait(fence, start, deadline, epoch, sequence);
    }

    private void ArmLateReadWait(ConsoleGpuReadFence.PendingReadTracker fence, long start, long deadline, ulong epoch, long sequence)
    {
        int timeoutMs = (int)Math.Clamp(deadline - Environment.TickCount64, 1, LateReadHardTimeoutMs);
        pendingWait = ThreadPool.RegisterWaitForSingleObject(
            fence.WaitHandle,
            (_, timedOut) => OnLateReadSignaled(start, deadline, epoch, sequence, timedOut),
            null,
            timeoutMs,
            executeOnlyOnce: true);
    }

    private void OnLateReadFallbackTimer(long start, ulong epoch, long sequence)
    {
        bool wasDisposed;
        using (renderGate.EnterScope())
        {
            if (pendingFallbackTimer == null) return;
            wasDisposed = disposed;
            StopLateRead();
        }
        ReleaseStalledResources();
        log("GpuLateReadFallbackReleased", $"elapsedMs={Environment.TickCount64 - start} epoch={epoch} seq={sequence} disposed={wasDisposed}");
        if (!wasDisposed) onLateReadCompleted?.Invoke();
    }

    private void OnLateReadSignaled(long start, long deadline, ulong epoch, long sequence, bool timedOut)
    {
        bool completed;
        bool deviceRemoved;
        bool wasDisposed;
        using (renderGate.EnterScope())
        {
            if (pendingFence == null) return;
            pendingWait?.Unregister(null);
            pendingWait = null;
            completed = pendingFence.IsComplete;
            deviceRemoved = !completed && pendingDevice != 0 && ConsoleGpuReadFence.GetDeviceRemovedReason(pendingDevice) < 0;
            if (!completed && !deviceRemoved && !timedOut)
            {
                long remaining = deadline - Environment.TickCount64;
                if (remaining > 0)
                {
                    ArmLateReadWait(pendingFence, start, deadline, epoch, sequence);
                    return;
                }
            }
            if (completed)
                pendingLease?.Complete();
            wasDisposed = disposed;
            StopLateRead();
        }
        ReleaseStalledResources();
        long elapsed = Environment.TickCount64 - start;
        if (completed || deviceRemoved)
        {
            log("GpuLateReadCompleted", $"elapsedMs={elapsed} epoch={epoch} seq={sequence} completed={completed} deviceRemoved={deviceRemoved}");
            if (!wasDisposed) onLateReadCompleted?.Invoke();
        }
        else
        {
            log("GpuLateReadHardTimeout", $"elapsedMs={elapsed} epoch={epoch} seq={sequence} disposed={wasDisposed}");
        }
    }

    // After quarantine and late-read settlement, tear down D3D11 resources once under renderGate.
    private void ReleaseStalledResources()
    {
        if (Interlocked.Exchange(ref stalledResourcesReleased, 1) != 0) return;
        using var guard = renderGate.EnterScope();
        TearDownDevice();
    }

    private void StopLateRead()
    {
        pendingWait?.Unregister(null);
        pendingWait = null;
        pendingFallbackTimer?.Dispose();
        pendingFallbackTimer = null;
        pendingLease?.Dispose();
        pendingLease = null;
        pendingFence?.Dispose();
        pendingFence = null;
        Release(ref pendingTexture);
        Release(ref pendingDevice);
    }

    private struct AdapterDesc
    {
        public fixed char Description[128];
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public long Luid;
    }

    internal void DetachSharedInputs()
    {
        using var guard = renderGate.EnterScope();
        if (readStalled) return;
        ClearSharedSlots();
        fullFramesRemaining = BufferCount;
        Array.Clear(dirtyHistory);
    }

    private void ClearSharedSlots()
    {
        readFence.Dispose();
        foreach (var (texture, mutex) in sharedSlots.Values)
        {
            nint t = texture, m = mutex;
            Release(ref m);
            Release(ref t);
        }
        if (sharedSlots.Count != 0 && !readStalled && context != 0 && device != 0 &&
            ConsoleGpuReadFence.GetDeviceRemovedReason(device) == 0)
            ((delegate* unmanaged[Stdcall]<nint, void>)Slot(context, 111))(context);
        sharedSlots.Clear();
        sharedEpoch = 0;
        sharedSequence = 0;
    }

    internal ConsoleGpuPresentResult TryPresent(ConsoleGpuFrame frame, double dipWidth, double dipHeight)
    {
        using var guard = renderGate.EnterScope();
        if (IsDisabled)
        {
            LastSharedPresentHr = unchecked((int)0x80004004);
            return ConsoleGpuPresentResult.PermanentFailure;
        }
        int hr = PresentShared(frame, dipWidth, dipHeight, out string stage);
        LastSharedPresentHr = hr;
        var result = ClassifyGpuPresentError(hr, stage, frame.IsLeased, readFence.LastDeviceRemovedHr);
        if (hr >= 0) return result;
        var output = OutputSize(frame, dipWidth, dipHeight);
        log("GpuPresentFailed", $"stage={stage} hr=0x{hr:X8} result={result} fence={readFence.Failure} fenceKind={readFence.Kind} removedHr=0x{readFence.LastDeviceRemovedHr:X8} adapter=0x{frame.AdapterLuid:X} epoch={frame.Epoch} seq={frame.Sequence} dst=backing size={frame.Width}x{frame.Height} out={output.Width}x{output.Height} prevOut={outputWidth}x{outputHeight} leased={frame.IsLeased} latencyWait={lastLatencyWait}");
        if (result == ConsoleGpuPresentResult.UnresolvedReadTimeout)
        {
            readStalled = true;
            if (swapChain != 0) bindSwapChain(0);
            WatchLateRead(frame);
            return result;
        }
        ClearSharedSlots();
        if (hr is DxgiErrorDeviceRemoved or DxgiErrorDeviceReset or DxgiErrorDeviceHung or DxgiErrorDriverInternalError
            or DxgiErrorNotFound or DxgiErrorInvalidCall) TearDownDevice();
        return result;
    }

    internal static ConsoleGpuPresentResult ClassifyGpuPresentError(int hr, string stage, bool leased = false, int removedHr = 0) => hr switch
    {
        unchecked((int)0x800705B4) when leased && stage == "CopyShared" && removedHr == 0
            => ConsoleGpuPresentResult.UnresolvedReadTimeout,
        >= 0 => ConsoleGpuPresentResult.Presented,
        unchecked((int)0x800705B4) or unchecked((int)0x80070006) or DxgiErrorDeviceRemoved or DxgiErrorDeviceHung
            or DxgiErrorDeviceReset or DxgiErrorWasStillDrawing or DxgiErrorDriverInternalError or DxgiErrorWaitTimeout
            or DxgiErrorNotFound => ConsoleGpuPresentResult.TransientFailure,
        DxgiErrorInvalidCall when stage is not ("Validate" or "AdapterMismatch" or "Sequence" or "SlotLimit")
            => ConsoleGpuPresentResult.TransientFailure,
        _ => ConsoleGpuPresentResult.PermanentFailure
    };

    // A notification owns a keyed-mutex turn even if the UI cannot display it.
    // Open only this frame's handle. No pixels are copied to the renderer.
    internal bool ReturnUndisplayed(ConsoleGpuFrame frame)
    {
        using var guard = renderGate.EnterScope();
        if (frame.IsLeased) { frame.CompleteRead(); return true; }
        if (IsDisabled || EnsureDevice(requiredAdapter: frame.AdapterLuid) < 0 || adapterLuid != frame.AdapterLuid || OpenSlot(frame, out var slot) < 0)
            return false;
        nint texture = slot.Texture, mutex = slot.Mutex;
        try
        {
            bool returned = ((delegate* unmanaged[Stdcall]<nint, ulong, uint, int>)Slot(mutex, 8))(mutex, frame.ReadKey, KeyedMutexAcquireTimeoutMs) == 0 &&
                ((delegate* unmanaged[Stdcall]<nint, ulong, int>)Slot(mutex, 9))(mutex, frame.ReturnKey) == 0;
            if (returned) frame.MarkSlotReturned();
            return returned;
        }
        finally { Release(ref mutex); Release(ref texture); }
    }

    private int PresentShared(ConsoleGpuFrame frame, double dipWidth, double dipHeight, out string stage)
    {
        stage = "Validate";
        const int invalid = unchecked((int)0x80070057);
        if (frame.Width is < 1 or > 8192 || frame.Height is < 1 or > 8192 || frame.Slot < 0 ||
            frame.Sequence <= 0 || frame.Texture.IsInvalid) return invalid;
        stage = "EnsureDevice";
        int hr = EnsureDevice(requiredAdapter: frame.AdapterLuid);
        if (hr < 0) return hr;
        stage = "AdapterMismatch";
        if (adapterLuid != frame.AdapterLuid) return invalid;
        var output = OutputSize(frame, dipWidth, dipHeight);
        if (!HasSurface(frame.Width, frame.Height))
        {
            stage = "EnsureSurface";
            hr = EnsureSurfaceResources(frame.Width, frame.Height, prepareOnly: true);
            if (hr < 0) return hr;
        }
        if (sharedEpoch != frame.Epoch)
        {
            ClearSharedSlots();
            sharedEpoch = frame.Epoch;
        }
        stage = "Sequence";
        if (frame.Sequence <= sharedSequence) return invalid;
        if (!sharedSlots.TryGetValue(frame.Slot, out var slot))
        {
            stage = "SlotLimit";
            if (sharedSlots.Count >= 64) return invalid;
            stage = "OpenSlot";
            hr = OpenSlot(frame, out slot);
            if (hr < 0) return hr;
            sharedSlots.Add(frame.Slot, slot);
        }

        stage = "Backing";
        hr = EnsureBackingTexture();
        if (hr < 0) return hr;
        stage = "CopyShared";
        hr = CopySharedFrame(frame, slot, backingTexture);
        if (hr < 0) return hr;
        latestFrameInSwapChain = false;
        hasFrame = true;
        sharedSequence = frame.Sequence;
        stage = "ResizeOutput";
        hr = ResizeOutput(output.Width, output.Height);
        if (hr < 0) return hr;
        var scale = ComputeScale(dipWidth, dipHeight, outputWidth, outputHeight);
        if (Math.Abs(scale.ScaleX - lastScaleX) > 1e-5f || Math.Abs(scale.ScaleY - lastScaleY) > 1e-5f)
        {
            stage = "Transform";
            hr = ApplyMatrixTransform(scale.ScaleX, scale.ScaleY);
            if (hr < 0) return hr;
        }
        stage = "Present";
        return PresentGpuBacking(dipWidth, dipHeight, frame.IsLeased);
    }

    private int CopySharedFrame(ConsoleGpuFrame frame, (nint Texture, nint Mutex) slot, nint destination)
    {
        if (frame.IsLeased)
        {
            if (!frame.MarkReadSubmitted()) return unchecked((int)0x80070006);
            CopyResource(destination, slot.Texture);
            if (!readFence.Wait(device, context))
                return readFence.LastDeviceRemovedHr < 0 ? readFence.LastDeviceRemovedHr : unchecked((int)0x800705B4);
            frame.CompleteRead();
            return 0;
        }
        int hr = ((delegate* unmanaged[Stdcall]<nint, ulong, uint, int>)Slot(slot.Mutex, 8))(slot.Mutex, frame.ReadKey, 16);
        if (hr == 0x102) return unchecked((int)0x800705B4);
        if (hr == 0x80) return DxgiErrorDeviceReset;
        if (hr < 0) return hr;
        try { CopyResource(destination, slot.Texture); }
        finally
        {
            hr = ((delegate* unmanaged[Stdcall]<nint, ulong, int>)Slot(slot.Mutex, 9))(slot.Mutex, frame.ReturnKey);
            if (hr == 0) frame.MarkSlotReturned();
        }
        return hr;
    }

    private int PresentGpuBacking(double dipWidth, double dipHeight, bool synchronize)
    {
        deferredDipWidth = dipWidth;
        deferredDipHeight = dipHeight;
        deferredGpuBacking = true;
        deferredSynchronize = synchronize;
        int hr = PresentFullFromBacking(synchronize);
        if (hr < 0 && IsOutputScaled && scalingUnavailable)
        {
            hr = ResizeOutput(width, height);
            var nativeScale = ComputeScale(dipWidth, dipHeight, width, height);
            if (hr >= 0) hr = ApplyMatrixTransform(nativeScale.ScaleX, nativeScale.ScaleY);
            if (hr >= 0) hr = PresentFullFromBacking(synchronize);
        }
        return hr;
    }

    private int PresentFullFromBacking(bool synchronize)
    {
        int wait = WaitForPresent();
        if (wait != 0) return wait > 0 ? 0 : wait;
        nint buffer = 0;
        int hr = GetSwapChainBuffer(0, &buffer);
        if (hr < 0) return hr;
        try
        {
            if (IsOutputScaled)
            {
                hr = DrawScaled(buffer);
                if (hr < 0)
                {
                    scalingUnavailable = true;
                    log("GpuViewportScalingUnavailable", $"hr=0x{hr:X8}");
                    return hr;
                }
            }
            else
            {
                hr = CopyLatestFrameTo(buffer);
                if (hr < 0) return hr;
            }
            return PresentFullBuffer(synchronize);
        }
        finally { Release(ref buffer); }
    }

    private int PresentFullBuffer(bool synchronize)
    {
        _ = synchronize;
        DxgiPresentParameters parameters = default;
        // Composition flip-sequential swap chains are always tear-free in DWM. Passing syncInterval=1
        // locks WaitableObject pacing to the virtual 60 Hz base clock on Win11 DRR panels even when
        // DCompositionBoostCompositorClock has boosted DWM to 120 Hz. Use syncInterval=0 so guest
        // frames above 60 FPS reach the boosted compositor clock without artificial 60 FPS throttling.
        int hr = Present1(&parameters, 0u);
        lastPresentOccluded = hr == DxgiStatusOccluded;
        fullFramesRemaining = BufferCount;
        Array.Clear(dirtyHistory);
        return hr;
    }

    private int OpenSlot(ConsoleGpuFrame frame, out (nint Texture, nint Mutex) slot)
    {
        slot = default;
        Guid deviceIid = new("a04bfb29-08ef-43d6-a49c-a9bdbdcbe686");
        Guid mutexIid = new("9d8e1289-d7b3-465f-8126-250e349af85d");
        Guid textureIid = IidID3D11Texture2D;
        nint device1 = 0, texture = 0, mutex = 0;
        bool retained = false;
        try
        {
            int hr = QueryInterface(device, &deviceIid, &device1);
            if (hr < 0) return hr;
            frame.Texture.DangerousAddRef(ref retained);
            hr = ((delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)Slot(device1, 48))(
                device1, frame.Texture.DangerousGetHandle(), &textureIid, &texture);
            if (hr < 0) return hr;
            D3D11Texture2DDesc desc;
            ((delegate* unmanaged[Stdcall]<nint, D3D11Texture2DDesc*, void>)Slot(texture, 10))(texture, &desc);
            if (desc.Width != frame.Width || desc.Height != frame.Height || desc.Format != FormatBgra8Unorm ||
                desc.MipLevels != 1 || desc.ArraySize != 1 || desc.SampleDescCount != 1 || desc.SampleDescQuality != 0)
                return unchecked((int)0x80070057);
            if (frame.IsLeased)
            {
                if ((desc.MiscFlags & 0x902) != 0x802) return unchecked((int)0x80070057);
            }
            else
            {
                hr = QueryInterface(texture, &mutexIid, &mutex);
                if (hr < 0) return hr;
            }
            slot = (texture, mutex);
            texture = mutex = 0;
            return 0;
        }
        finally
        {
            if (retained) frame.Texture.DangerousRelease();
            Release(ref mutex);
            Release(ref texture);
            Release(ref device1);
        }
    }

    // Probes a 12-point grid from the current GPU backing texture to detect transitional solid-black
    // or flat dark LogonUI frames emitted by Windows Enhanced Session before real UI is painted.
    internal bool IsBackingTransitionalBlank()
    {
        using var guard = renderGate.EnterScope();
        if (IsDisabled || !hasFrame || backingTexture == 0 || device == 0 || context == 0 || width < 8 || height < 8)
            return false;

        if (blankProbeTexture == 0)
        {
            var desc = new D3D11Texture2DDesc
            {
                Width = ConsoleDisplayPolicy.BlankProbePointCount,
                Height = 1,
                MipLevels = 1,
                ArraySize = 1,
                Format = FormatBgra8Unorm,
                SampleDescCount = 1,
                Usage = UsageStaging,
                CPUAccessFlags = 0x20000
            };
            nint created = 0;
            int createHr = ((delegate* unmanaged[Stdcall]<nint, D3D11Texture2DDesc*, nint, nint*, int>)Slot(device, 5))(
                device, &desc, 0, &created);
            if (createHr < 0 || created == 0) return false;
            blankProbeTexture = created;
        }

        Span<(int X, int Y)> points = stackalloc (int X, int Y)[ConsoleDisplayPolicy.BlankProbePointCount];
        ConsoleDisplayPolicy.GetBlankProbeCoordinates(width, height, points);
        for (int i = 0; i < points.Length; i++)
        {
            var box = new D3D11Box
            {
                Left = (uint)points[i].X,
                Top = (uint)points[i].Y,
                Front = 0,
                Right = (uint)(points[i].X + 1),
                Bottom = (uint)(points[i].Y + 1),
                Back = 1
            };
            CopySubresourceRegion(blankProbeTexture, (uint)i, 0, backingTexture, &box);
        }

        D3D11MappedSubresource mapped;
        int mapHr = ((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, D3D11MappedSubresource*, int>)Slot(context, 14))(
            context, blankProbeTexture, 0, 1, 0, &mapped); // READ, wait for tiny 48-byte copy
        if (mapHr < 0 || mapped.Data == null) return false;
        try
        {
            const int sampleBytes = ConsoleDisplayPolicy.BlankProbePointCount * 4;
            Span<byte> samples = stackalloc byte[sampleBytes];
            new ReadOnlySpan<byte>(mapped.Data, sampleBytes).CopyTo(samples);
            return ConsoleDisplayPolicy.IsTransitionalBlankBgraSamples(samples);
        }
        finally
        {
            ((delegate* unmanaged[Stdcall]<nint, nint, uint, void>)Slot(context, 15))(context, blankProbeTexture, 0);
        }
    }

    // A screenshot owns its staging copy while UI rendering continues on another dispatcher.
    internal Readback? BeginReadback()
    {
        using var guard = renderGate.EnterScope();
        if (IsDisabled || !hasFrame) return null;
        var desc = new D3D11Texture2DDesc { Width = (uint)width, Height = (uint)height, MipLevels = 1,
            ArraySize = 1, Format = FormatBgra8Unorm, SampleDescCount = 1, Usage = UsageStaging, CPUAccessFlags = 0x20000 };
        nint staging = 0;
        int hr = ((delegate* unmanaged[Stdcall]<nint, D3D11Texture2DDesc*, nint, nint*, int>)Slot(device, 5))(device, &desc, 0, &staging);
        if (hr < 0 || staging == 0) return null;
        if (CopyLatestFrameTo(staging) < 0)
        {
            Release(ref staging);
            return null;
        }
        ((delegate* unmanaged[Stdcall]<nint, void>)Slot(context, 111))(context); // Flush
        ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(context, 1))(context);
        return new(context, staging, width, height, renderGate, () => readStalled);
    }

    internal sealed class Readback(nint sourceContext, nint staging, int width, int height, Lock renderGate, Func<bool> stalled) : IDisposable
    {
        private nint ctx = sourceContext, texture = staging;

        internal ConsoleFrame? Read()
        {
            using var guard = renderGate.EnterScope();
            if (ctx == 0 || stalled()) return null;
            D3D11MappedSubresource mapped;
            int hr = ((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, D3D11MappedSubresource*, int>)Slot(ctx, 14))(
                ctx, texture, 0, 1, 0x100000, &mapped); // READ, DO_NOT_WAIT
            if (hr == unchecked((int)0x887A000A)) return null;
            System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(hr);
            try
            {
                int stride = checked(width * 4);
                var pixels = new byte[checked(stride * height)];
                for (int y = 0; y < height; y++)
                    new ReadOnlySpan<byte>((byte*)mapped.Data + y * (long)mapped.RowPitch, stride).CopyTo(pixels.AsSpan(y * stride));
                return new(width, height, stride, pixels, 1);
            }
            finally { ((delegate* unmanaged[Stdcall]<nint, nint, uint, void>)Slot(ctx, 15))(ctx, texture, 0); }
        }

        public void Dispose()
        {
            using var guard = renderGate.EnterScope();
            Release(ref texture);
            Release(ref ctx);
        }
    }
}
