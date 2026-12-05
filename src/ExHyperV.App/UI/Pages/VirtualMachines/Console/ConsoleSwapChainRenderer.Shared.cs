using ExHyperV.App.UI.Shared.ConsoleHost;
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

    internal int LastSharedPresentHr { get; private set; }

    private struct AdapterDesc
    {
        public fixed char Description[128];
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public long Luid;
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
        var result = ClassifyGpuPresentError(hr, stage);
        if (hr >= 0) return result;
        string fenceFailure = readFence.Failure;
        log("GpuPresentFailed", $"stage={stage} hr=0x{hr:X8} result={result} fence={fenceFailure} size={frame.Width}x{frame.Height} out={outputWidth}x{outputHeight} leased={frame.IsLeased}");
        ClearSharedSlots();
        if (hr is DxgiErrorDeviceRemoved or DxgiErrorDeviceReset or DxgiErrorDeviceHung or DxgiErrorDriverInternalError
            or DxgiErrorNotFound or DxgiErrorInvalidCall) TearDownDevice();
        return result;
    }

    internal static ConsoleGpuPresentResult ClassifyGpuPresentError(int hr, string stage) => hr switch
    {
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
        if (EnsureDevice(requiredAdapter: frame.AdapterLuid) < 0 || adapterLuid != frame.AdapterLuid || OpenSlot(frame, out var slot) < 0)
            return false;
        nint texture = slot.Texture, mutex = slot.Mutex;
        try
        {
            return ((delegate* unmanaged[Stdcall]<nint, ulong, uint, int>)Slot(mutex, 8))(mutex, frame.ReadKey, KeyedMutexAcquireTimeoutMs) == 0 &&
                ((delegate* unmanaged[Stdcall]<nint, ulong, int>)Slot(mutex, 9))(mutex, frame.ReturnKey) == 0;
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
            hr = EnsureSurfaceResources(frame.Width, frame.Height, output.Width, output.Height);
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

        if (output.Width != width || output.Height != height)
        {
            // The scaler and screenshots both need this full-resolution source. Replace it
            // before resizing so there is no need to save the previous swap-chain frame.
            stage = "Backing";
            hr = EnsureBackingTexture();
            if (hr < 0) return hr;
            stage = "CopyShared";
            hr = CopySharedFrame(frame, slot, backingTexture);
            if (hr < 0) return hr;
            latestFrameInSwapChain = false;
        }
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
        if (IsOutputScaled)
        {
            stage = "PresentScaled";
            hr = PresentGpuBacking(dipWidth, dipHeight, frame.IsLeased);
        }
        else
        {
            nint buffer = 0;
            stage = "GetBuffer";
            hr = GetSwapChainBuffer(0, &buffer);
            if (hr < 0) return hr;
            stage = "CopyShared";
            try { hr = CopySharedFrame(frame, slot, buffer); }
            finally { Release(ref buffer); }
            if (hr < 0) return hr;
            stage = "Present";
            hr = PresentFullBuffer(frame.IsLeased);
            latestFrameInSwapChain = hr >= 0;
        }
        hasFrame = hr >= 0;
        if (hasFrame) sharedSequence = frame.Sequence;
        return hr;
    }

    private int CopySharedFrame(ConsoleGpuFrame frame, (nint Texture, nint Mutex) slot, nint destination)
    {
        if (frame.IsLeased)
        {
            CopyResource(destination, slot.Texture);
            if (!readFence.Wait(device, context)) return unchecked((int)0x800705B4);
            frame.CompleteRead();
            return 0;
        }
        int hr = ((delegate* unmanaged[Stdcall]<nint, ulong, uint, int>)Slot(slot.Mutex, 8))(slot.Mutex, frame.ReadKey, 16);
        if (hr == 0x102) return unchecked((int)0x800705B4);
        if (hr == 0x80) return DxgiErrorDeviceReset;
        if (hr < 0) return hr;
        try { CopyResource(destination, slot.Texture); }
        finally { hr = ((delegate* unmanaged[Stdcall]<nint, ulong, int>)Slot(slot.Mutex, 9))(slot.Mutex, frame.ReturnKey); }
        return hr;
    }

    private int PresentGpuBacking(double dipWidth, double dipHeight, bool synchronize)
    {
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
        DxgiPresentParameters parameters = default;
        int hr = Present1(&parameters, synchronize ? 1u : 0u);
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

    // A screenshot owns its staging copy while UI rendering continues on another dispatcher.
    internal Readback? BeginReadback()
    {
        using var guard = renderGate.EnterScope();
        if (!hasFrame) return null;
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
        return new(context, staging, width, height, renderGate);
    }

    internal sealed class Readback(nint sourceContext, nint staging, int width, int height, Lock renderGate) : IDisposable
    {
        private nint ctx = sourceContext, texture = staging;

        internal ConsoleFrame? Read()
        {
            using var guard = renderGate.EnterScope();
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

        public void Dispose() { Release(ref texture); Release(ref ctx); }
    }
}
