using System.Runtime.InteropServices;
using ExHyperV.Services;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

// Presents BGRA32 console frames through a composition swap chain bound to a SwapChainPanel.
// Maintains a GPU backing texture and tracks per-frame dirty history so partial updates upload
// and copy only changed rectangles while keeping all flip-sequential buffers coherent.
internal sealed unsafe partial class ConsoleSwapChainRenderer(Func<nint, int> bindSwapChain,
    Func<(float X, float Y)> compositionScale, Action<string, string> log, Action? onLateReadCompleted = null,
    Action? onDeferredPresentReady = null) : IDisposable
{
    private const int BufferCount = 3;
    // With a triple-buffered composition swap chain, MaximumFrameLatency=1 stalls foreground MPO
    // Independent Flip on Windows 11 DRR displays to the virtual 60 Hz scanout retirement (~16.67 ms)
    // even when DCompositionBoostCompositorClock boosts DWM to 120 Hz and Present1 uses syncInterval=0.
    // Using 2 allows full 120 Hz+ scanout while preserving backpressure for occluded swap chains.
    private const uint MaxFrameLatency = 2;
    // Exceeds two 60 Hz VBlank intervals (33.33 ms) so normal 60 Hz scanout does not spuriously
    // time out while still unblocking quickly if DWM pauses signaling an occluded swap chain.
    private const uint PresentLatencyWaitTimeoutMs = 40;
    private const int DeferredPresentRetryMs = 4;
    private const int DriverHardware = 1;
    private const int DriverWarp = 5;
    private const uint CreateDeviceBgraSupport = 0x20;
    private const uint D3D11SdkVersion = 7;
    private const uint FormatBgra8Unorm = 87;
    private const uint UsageRenderTargetOutput = 0x20;
    private const uint FrameLatencyWaitableObject = 0x40;
    private const int ScalingStretch = 0;
    private const int SwapEffectFlipSequential = 3;
    private const int AlphaModeIgnore = 3;
    private const uint UsageDefault = 0;
    private const uint UsageStaging = 3;
    private const uint BindShaderResource = 0x8;
    private const int DxgiStatusOccluded = 0x087A0001;
    private const int DxgiErrorInvalidCall = unchecked((int)0x887A0001);
    private const int DxgiErrorNotFound = unchecked((int)0x887A0002);
    private const int DxgiErrorDeviceHung = unchecked((int)0x887A0006);
    private const int DxgiErrorWasStillDrawing = unchecked((int)0x887A000A);
    private const int DxgiErrorDriverInternalError = unchecked((int)0x887A0020);
    private const int DxgiErrorWaitTimeout = unchecked((int)0x887A0027);
    private const int DxgiErrorDeviceRemoved = unchecked((int)0x887A0005);
    private const int DxgiErrorDeviceReset = unchecked((int)0x887A0007);

    private static readonly Guid IidID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    private static readonly Guid IidIDXGIDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private static readonly Guid IidIDXGIFactory2 = new("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
    private static readonly Guid IidIDXGISwapChain2 = new("a8be2ac4-199f-4946-b331-79599fb98de7");

    private readonly ConsoleFrameRegion[]?[] dirtyHistory = new ConsoleFrameRegion[BufferCount - 1][];
    private readonly List<ConsoleFrameRegion> scratchRegions = new(ConsoleDamageAccumulator.RegionLimit + 2);
    // A synchronous window stretch can run on the UI thread while the render worker is presenting.
    private readonly Lock renderGate = new();
    private nint device;
    private nint context;
    private nint factory;
    private nint swapChain;
    private uint swapChainFlags;
    private nint frameLatencyHandle;
    private nint backingTexture;
    private bool latestFrameInSwapChain;
    private nint moveTexture;
    private int width;
    private int height;
    private int fullFramesRemaining;
    private float lastScaleX;
    private float lastScaleY;
    private bool usingWarp;
    private bool hasFrame;
    private bool lastPresentOccluded;
    private bool disabled;
    private volatile bool readStalled;
    private volatile bool presentPending;
    private Timer? deferredPresentTimer;
    private double deferredDipWidth;
    private double deferredDipHeight;
    private bool deferredGpuBacking;
    private bool deferredSynchronize;
    private long? latencyTimeoutStarted;
    private long nextLatencyLog;
    private string lastLatencyWait = "None";
    internal bool IsReadStalled => readStalled;
    internal bool IsPresentPending => presentPending;
    private bool disposed;

    /// <summary>Retries a frame whose Present1 was deferred by a WaitForPresent timeout without dropping it.</summary>
    internal bool TryFlushPendingPresent()
    {
        using var guard = renderGate.EnterScope();
        if (!presentPending || IsDisabled || swapChain == 0 || !hasFrame)
        {
            StopDeferredPresentRetry();
            return false;
        }

        int hr = deferredGpuBacking
            ? PresentGpuBacking(deferredDipWidth, deferredDipHeight, deferredSynchronize)
            : PresentFromBacking([]);
        if (hr < 0)
        {
            log("SwapChainDeferredPresentFailed", $"hr=0x{hr:X8} gpu={deferredGpuBacking}");
            TearDownDevice();
            return false;
        }
        return !presentPending;
    }

    internal void Prewarm(long adapterLuid)
    {
        using var guard = renderGate.EnterScope();
        if (IsDisabled || adapterLuid == 0 ||
            (device != 0 && context != 0 && factory != 0 && this.adapterLuid == adapterLuid)) return;
        if (EnsureDevice(requiredAdapter: adapterLuid) < 0) TearDownDevice();
    }

    internal bool IsDisabled => disabled || disposed || readStalled;
    internal bool HasSurface(int sourceWidth, int sourceHeight) =>
        !IsDisabled && swapChain != 0 && width == sourceWidth && height == sourceHeight;

    internal bool TryPresent(ConsoleFrame frame, ConsoleFrameDamage damage, double surfaceDipWidth, double surfaceDipHeight)
    {
        using var guard = renderGate.EnterScope();
        if (IsDisabled || frame.Width <= 0 || frame.Height <= 0) return false;
        if (!presentPending && hasFrame && width == frame.Width && height == frame.Height && !damage.Full &&
            damage.Dirty.Length == 0 && damage.Moves.Length == 0) return true;

        for (int attempt = 0; attempt < 2; attempt++)
        {
            int hr = TryPresentCore(frame, damage, surfaceDipWidth, surfaceDipHeight, out bool recreated);
            if (hr >= 0) return true;

            log("SwapChainPresentFailed", $"hr=0x{hr:X8} warp={usingWarp} attempt={attempt}");
            bool canRecover = attempt == 0 && (hr == DxgiErrorDeviceRemoved || hr == DxgiErrorDeviceReset || !recreated);
            TearDownDevice();
            if (!canRecover) break;
            damage = ConsoleFrameDamage.FullFrame;
        }

        disabled = true;
        TearDownDevice();
        return false;
    }

    internal bool UpdateDisplaySize(double surfaceDipWidth, double surfaceDipHeight)
    {
        using var guard = renderGate.EnterScope();
        if (IsDisabled || swapChain == 0 || width <= 0 || height <= 0) return true;
        var (scaleX, scaleY) = ComputeScale(surfaceDipWidth, surfaceDipHeight, outputWidth, outputHeight);
        if (!presentPending && Math.Abs(scaleX - lastScaleX) <= 1e-5f && Math.Abs(scaleY - lastScaleY) <= 1e-5f) return true;

        int hr = ApplyMatrixTransform(scaleX, scaleY);
        if (hr < 0)
        {
            log("SwapChainTransformFailed", $"hr=0x{hr:X8}");
            if (hr is DxgiErrorDeviceRemoved or DxgiErrorDeviceReset or DxgiErrorDeviceHung or DxgiErrorDriverInternalError) TearDownDevice();
            return false;
        }

        if (!hasFrame) return true;
        hr = IsOutputScaled || latestFrameInSwapChain
            ? PresentGpuBacking(surfaceDipWidth, surfaceDipHeight, IsOutputScaled)
            : PresentFromBacking([]);
        if (hr >= 0) return true;
        log("SwapChainResizePresentFailed", $"hr=0x{hr:X8} scaled={IsOutputScaled}");
        TearDownDevice();
        return false;
    }

    internal void Clear()
    {
        using var guard = renderGate.EnterScope();
        if (readStalled) return;
        if (swapChain != 0) log("SwapChainCleared", $"out={outputWidth}x{outputHeight}");
        disabled = false;
        hasFrame = false;
        lastPresentOccluded = false;
        fullFramesRemaining = 0;
        width = height = 0;
        lastScaleX = lastScaleY = 0;
        Array.Clear(dirtyHistory);
        ReleaseSwapChainResources();
    }

    public void Dispose()
    {
        bool releaseStalledNow = false;
        using (renderGate.EnterScope())
        {
            if (disposed) return;
            disposed = true;
            if (readStalled)
            {
                // Do not stop an in-flight GPU copy or release shared-slot leases / D3D11 device before
                // the read fence (or fallback safety timer / hard timeout) settles, preventing DMA UAF.
                if (HasPendingLateRead) return;
                releaseStalledNow = true;
            }
            else
            {
                TearDownDevice();
                return;
            }
        }
        if (releaseStalledNow)
            ThreadPool.QueueUserWorkItem(_ => ReleaseStalledResources());
    }

    private int TryPresentCore(
        ConsoleFrame frame,
        ConsoleFrameDamage damage,
        double surfaceDipWidth,
        double surfaceDipHeight,
        out bool recreated)
    {
        recreated = false;
        int hr = EnsureDevice();
        if (hr < 0) return hr;

        bool sizeChanged = swapChain == 0 || width != frame.Width || height != frame.Height || IsOutputScaled;
        if (sizeChanged)
        {
            hr = EnsureSurfaceResources(frame.Width, frame.Height);
            if (hr < 0 && !usingWarp)
            {
                TearDownDevice();
                hr = EnsureDevice(forceWarp: true);
                if (hr >= 0) hr = EnsureSurfaceResources(frame.Width, frame.Height);
            }
            if (hr < 0) return hr;
            recreated = true;
        }
        if (!hasFrame) damage = ConsoleFrameDamage.FullFrame;

        var (scaleX, scaleY) = ComputeScale(surfaceDipWidth, surfaceDipHeight, width, height);
        if (Math.Abs(scaleX - lastScaleX) > 1e-5f || Math.Abs(scaleY - lastScaleY) > 1e-5f)
        {
            hr = ApplyMatrixTransform(scaleX, scaleY);
            if (hr < 0) return hr;
        }

        ConsoleFrameRegion[] dirty = damage.Full ? [new(0, 0, width, height)] : damage.Dirty;
        hr = damage.Full ? EnsureBackingTexture() : EnsureBackingFrame();
        if (hr < 0) return hr;
        if (!damage.Full && damage.Moves.Length != 0)
        {
            hr = ApplyMoves(damage.Moves);
            if (hr < 0) return hr;
        }
        fixed (byte* source = frame.Pixels)
        {
            foreach (var rect in dirty)
            {
                var box = ToBox(rect);
                byte* pixels = source + (long)rect.Y * frame.Stride + (long)rect.X * 4;
                ((delegate* unmanaged[Stdcall]<nint, nint, uint, D3D11Box*, byte*, uint, uint, void>)Slot(context, 48))(
                    context, backingTexture, 0, &box, pixels, (uint)frame.Stride, 0);
            }
        }
        latestFrameInSwapChain = false;
        ConsoleFrameRegion[] historyEntry;
        if (damage.Moves.Length == 0) historyEntry = dirty;
        else
        {
            historyEntry = new ConsoleFrameRegion[dirty.Length + damage.Moves.Length];
            Array.Copy(dirty, historyEntry, dirty.Length);
            for (int i = 0; i < damage.Moves.Length; i++) historyEntry[dirty.Length + i] = damage.Moves[i].Destination;
        }
        hr = PresentFromBacking(historyEntry);
        if (hr < 0) return hr;

        hasFrame = true;
        return hr;
    }

    private int EnsureDevice(bool forceWarp = false, long? requiredAdapter = null)
    {
        if (device != 0 && context != 0 && factory != 0 && (requiredAdapter == null || adapterLuid == requiredAdapter)) return 0;
        TearDownDevice();

        int hr;
        if (requiredAdapter is long luid)
        {
            nint selected = ExHyperV.ConsoleIpc.ConsoleGpuAdapter.Open(luid);
            if (selected == 0) return DxgiErrorNotFound;
            try
            {
                hr = D3D11CreateDevice(selected, 0, 0, CreateDeviceBgraSupport, null, 0, D3D11SdkVersion,
                    out device, out _, out context);
                usingWarp = false;
            }
            finally { Release(ref selected); }
        }
        else if (!forceWarp)
        {
            hr = CreateD3DDevice(DriverHardware, out device, out context);
            if (hr >= 0) usingWarp = false;
            else
            {
                hr = CreateD3DDevice(DriverWarp, out device, out context);
                usingWarp = hr >= 0;
            }
        }
        else
        {
            hr = CreateD3DDevice(DriverWarp, out device, out context);
            usingWarp = hr >= 0;
        }
        if (hr < 0) return hr;

        nint dxgiDevice = 0, adapter = 0;
        try
        {
            var iidDxgiDevice = IidIDXGIDevice;
            hr = QueryInterface(device, &iidDxgiDevice, &dxgiDevice);
            if (hr < 0 || dxgiDevice == 0) return hr < 0 ? hr : unchecked((int)0x80004002);

            hr = ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(dxgiDevice, 7))(dxgiDevice, &adapter);
            if (hr < 0 || adapter == 0) return hr < 0 ? hr : unchecked((int)0x80004002);

            AdapterDesc desc;
            hr = ((delegate* unmanaged[Stdcall]<nint, AdapterDesc*, int>)Slot(adapter, 8))(adapter, &desc);
            if (hr < 0) return hr;
            adapterLuid = desc.Luid;

            var iidFactory2 = IidIDXGIFactory2;
            nint factoryPtr = 0;
            hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(adapter, 6))(adapter, &iidFactory2, &factoryPtr);
            if (hr < 0 || factoryPtr == 0) return hr < 0 ? hr : unchecked((int)0x80004002);
            factory = factoryPtr;

            return 0;
        }
        finally
        {
            Release(ref adapter);
            Release(ref dxgiDevice);
        }
    }

    private int EnsureSurfaceResources(int targetWidth, int targetHeight, bool prepareOnly = false)
    {
        ReleaseScaler();
        latestFrameInSwapChain = false;
        Release(ref backingTexture);
        Release(ref moveTexture);
        Release(ref blankProbeTexture);
        ClearSharedSlots();
        hasFrame = false;
        lastPresentOccluded = false;
        Array.Clear(dirtyHistory);

        int hr = prepareOnly ? 0 : ResizeOutput(targetWidth, targetHeight);
        if (hr >= 0)
        {
            width = targetWidth;
            height = targetHeight;
            fullFramesRemaining = BufferCount;
        }
        return hr;
    }

    private int ResizeOutput(int targetWidth, int targetHeight)
    {
        if (swapChain != 0 && outputWidth == targetWidth && outputHeight == targetHeight) return 0;
        ReleaseScaler();
        int hr;
        int resizeError = 0;
        if (swapChain != 0)
        {
            if (latestFrameInSwapChain)
            {
                hr = EnsureBackingFrame();
                if (hr < 0) return hr;
            }
            hr = ((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, uint, uint, int>)Slot(swapChain, 13))(
                swapChain, BufferCount, (uint)targetWidth, (uint)targetHeight, FormatBgra8Unorm, swapChainFlags);
            if (hr == DxgiErrorInvalidCall)
            {
                resizeError = hr;
                ReleaseOutputChain();
                ClearContextState();
            }
            else if (hr < 0) return hr;
            else
            {
                fullFramesRemaining = BufferCount;
                Array.Clear(dirtyHistory);
                log("SwapChainResized", $"from={outputWidth}x{outputHeight} to={targetWidth}x{targetHeight}");
            }
        }
        if (swapChain == 0)
        {
            var desc = new DxgiSwapChainDesc1
            {
                Width = (uint)targetWidth,
                Height = (uint)targetHeight,
                Format = FormatBgra8Unorm,
                SampleDescCount = 1,
                BufferUsage = UsageRenderTargetOutput,
                BufferCount = BufferCount,
                Scaling = ScalingStretch,
                SwapEffect = SwapEffectFlipSequential,
                AlphaMode = AlphaModeIgnore,
                Flags = FrameLatencyWaitableObject
            };
            hr = CreateCompositionSwapChain(desc);
            if (hr < 0)
            {
                desc.Flags = 0;
                hr = CreateCompositionSwapChain(desc);
                if (hr < 0) return hr;
            }

            hr = bindSwapChain(swapChain);
            if (hr < 0)
            {
                ReleaseOutputChain();
                return hr;
            }
            log("SwapChainCreated", $"size={targetWidth}x{targetHeight} flags=0x{swapChainFlags:X} warp={usingWarp} recreated={resizeError < 0}");
            if (resizeError < 0)
            {
                fullFramesRemaining = BufferCount;
                Array.Clear(dirtyHistory);
                log("SwapChainResizeRecreated", $"size={targetWidth}x{targetHeight} hr=0x{resizeError:X8}");
            }
        }

        outputWidth = targetWidth;
        outputHeight = targetHeight;
        lastScaleX = lastScaleY = 0;
        return 0;
    }

    private int CreateCompositionSwapChain(DxgiSwapChainDesc1 desc)
    {
        nint chain1 = 0, chain2 = 0;
        try
        {
            int hr = ((delegate* unmanaged[Stdcall]<nint, nint, DxgiSwapChainDesc1*, nint, nint*, int>)Slot(factory, 24))(
                factory, device, &desc, 0, &chain1);
            if (hr < 0 || chain1 == 0) return hr < 0 ? hr : unchecked((int)0x80004005);
            var iid = IidIDXGISwapChain2;
            hr = QueryInterface(chain1, &iid, &chain2);
            if (hr < 0 || chain2 == 0) return hr < 0 ? hr : unchecked((int)0x80004002);
            if ((desc.Flags & FrameLatencyWaitableObject) != 0)
            {
                // IDXGISwapChain2 in dxgi1_3.h: SetMaximumFrameLatency, GetFrameLatencyWaitableObject.
                hr = ((delegate* unmanaged[Stdcall]<nint, uint, int>)Slot(chain2, 31))(chain2, MaxFrameLatency);
                if (hr < 0) return hr;
                frameLatencyHandle = ((delegate* unmanaged[Stdcall]<nint, nint>)Slot(chain2, 33))(chain2);
                if (frameLatencyHandle == 0) return unchecked((int)0x80004005);
            }
            swapChainFlags = desc.Flags;
            swapChain = chain2;
            chain2 = 0;
            return 0;
        }
        finally { Release(ref chain2); Release(ref chain1); }
    }

    private int GetSwapChainBuffer(uint index, nint* buffer)
    {
        var iid = IidID3D11Texture2D;
        return ((delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)Slot(swapChain, 9))(swapChain, index, &iid, buffer);
    }

    private int CopyLatestFrameTo(nint destination)
    {
        if (!latestFrameInSwapChain)
        {
            CopyResource(destination, backingTexture);
            return 0;
        }

        // D3D11 FLIP_SEQUENTIAL rotates buffer 0 to the end of the chain on present.
        nint previous = 0;
        int hr = GetSwapChainBuffer(BufferCount - 1, &previous);
        if (hr < 0) return hr;
        try { CopyResource(destination, previous); }
        finally { Release(ref previous); }
        return 0;
    }

    private int EnsureBackingFrame()
    {
        int hr = EnsureBackingTexture();
        if (hr >= 0 && latestFrameInSwapChain)
        {
            hr = CopyLatestFrameTo(backingTexture);
            if (hr >= 0) latestFrameInSwapChain = false;
        }
        return hr;
    }

    private int EnsureBackingTexture()
    {
        if (backingTexture != 0) return 0;
        var backingDesc = new D3D11Texture2DDesc
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = FormatBgra8Unorm,
            SampleDescCount = 1,
            Usage = UsageDefault,
            BindFlags = BindShaderResource
        };
        nint backingPtr = 0;
        int hr = ((delegate* unmanaged[Stdcall]<nint, D3D11Texture2DDesc*, nint, nint*, int>)Slot(device, 5))(
            device, &backingDesc, 0, &backingPtr);
        if (hr < 0 || backingPtr == 0) return hr < 0 ? hr : unchecked((int)0x80004005);
        backingTexture = backingPtr;
        return 0;
    }

    private int ApplyMoves(ConsoleFrameMove[] moves)
    {
        if (moveTexture == 0)
        {
            var desc = new D3D11Texture2DDesc { Width = (uint)width, Height = (uint)height, MipLevels = 1,
                ArraySize = 1, Format = FormatBgra8Unorm, SampleDescCount = 1 };
            nint texture = 0;
            int hr = ((delegate* unmanaged[Stdcall]<nint, D3D11Texture2DDesc*, nint, nint*, int>)Slot(device, 5))(
                device, &desc, 0, &texture);
            if (hr < 0) return hr;
            moveTexture = texture;
        }
        // All move sources refer to the same base frame, including overlapping moves.
        CopyResource(moveTexture, backingTexture);
        foreach (var move in moves)
        {
            var box = ToBox(move.Destination with { X = move.SourceX, Y = move.SourceY });
            CopySubresourceRegion(backingTexture, (uint)move.Destination.X, (uint)move.Destination.Y, moveTexture, &box);
        }
        return 0;
    }

    private int PresentFromBacking(ConsoleFrameRegion[] changes)
    {
        deferredGpuBacking = false;
        int wait = WaitForPresent();
        if (wait != 0) return wait > 0 ? 0 : wait;
        nint buffer = 0;
        int hr = GetSwapChainBuffer(0, &buffer);
        if (hr < 0) return hr;
        try
        {
            var full = new ConsoleFrameRegion(0, 0, width, height);
            bool copyAll = fullFramesRemaining > 0 || ContainsRegion(changes, full);
            scratchRegions.Clear();
            if (!copyAll)
            {
                for (int h = 0; h < dirtyHistory.Length; h++)
                {
                    if (dirtyHistory[h] is { } prior && !AddUniqueRegions(prior, full)) { copyAll = true; break; }
                }
                if (!copyAll && !AddUniqueRegions(changes, full)) copyAll = true;
            }
            NativeRect* rects = stackalloc NativeRect[ConsoleDamageAccumulator.RegionLimit];
            DxgiPresentParameters parameters = default;
            if (copyAll || scratchRegions.Count == 0) CopyResource(buffer, backingTexture);
            else
            {
                for (int i = 0; i < scratchRegions.Count; i++)
                {
                    var r = scratchRegions[i];
                    var box = ToBox(r);
                    CopySubresourceRegion(buffer, (uint)r.X, (uint)r.Y, backingTexture, &box);
                    rects[i] = new() { Left = r.X, Top = r.Y, Right = r.X + r.Width, Bottom = r.Y + r.Height };
                }
                parameters.DirtyRectsCount = (uint)scratchRegions.Count;
                parameters.DirtyRects = rects;
            }
            // Composition flip-sequential swap chains are always composited tear-free by DWM.
            // Use syncInterval=0 so Windows 11 DRR virtual-60Hz pacing does not cap boosted 120Hz+ panels;
            // presentation cadence is already paced by incoming guest frames via FramePresenter.
            hr = Present1(&parameters, 0u);
            lastPresentOccluded = hr == DxgiStatusOccluded;
            if (lastPresentOccluded)
            {
                fullFramesRemaining = BufferCount;
                Array.Clear(dirtyHistory);
            }
            else if (hr >= 0)
            {
                if (fullFramesRemaining > 0) fullFramesRemaining--;
                Array.Copy(dirtyHistory, 1, dirtyHistory, 0, dirtyHistory.Length - 1);
                dirtyHistory[^1] = changes;
            }
            return hr;
        }
        finally { Release(ref buffer); }
    }

    private static bool ContainsRegion(ConsoleFrameRegion[] items, ConsoleFrameRegion target)
    {
        for (int i = 0; i < items.Length; i++)
            if (items[i] == target) return true;
        return false;
    }

    private bool AddUniqueRegions(ConsoleFrameRegion[] items, ConsoleFrameRegion full)
    {
        for (int i = 0; i < items.Length; i++)
        {
            var region = items[i];
            if (region == full) return false;
            bool seen = false;
            for (int j = 0; j < scratchRegions.Count; j++)
            {
                if (scratchRegions[j] == region) { seen = true; break; }
            }
            if (!seen)
            {
                if (scratchRegions.Count >= ConsoleDamageAccumulator.RegionLimit) return false;
                scratchRegions.Add(region);
            }
        }
        return true;
    }

    private int ApplyMatrixTransform(float scaleX, float scaleY)
    {
        var matrix = new DxgiMatrix3x2F { M11 = scaleX, M22 = scaleY };
        int hr = ((delegate* unmanaged[Stdcall]<nint, DxgiMatrix3x2F*, int>)Slot(swapChain, 34))(swapChain, &matrix);
        if (hr >= 0)
        {
            lastScaleX = scaleX;
            lastScaleY = scaleY;
        }
        return hr;
    }

    private (float ScaleX, float ScaleY) ComputeScale(double surfaceDipWidth, double surfaceDipHeight, int frameWidth, int frameHeight)
    {
        if (surfaceDipWidth > 0 && surfaceDipHeight > 0 && double.IsFinite(surfaceDipWidth) && double.IsFinite(surfaceDipHeight))
            return ((float)(surfaceDipWidth / frameWidth), (float)(surfaceDipHeight / frameHeight));

        var (x, y) = compositionScale();
        return (x > 0 ? 1f / x : 1f, y > 0 ? 1f / y : 1f);
    }

    private int WaitForPresent()
    {
        uint result = frameLatencyHandle == 0 ? 0 : WaitForSingleObject(frameLatencyHandle, PresentLatencyWaitTimeoutMs);
        if (result == 0)
        {
            StopDeferredPresentRetry();
            if (latencyTimeoutStarted is long started)
            {
                log("SwapChainLatencyRecovered", $"elapsedMs={Environment.TickCount64 - started} out={outputWidth}x{outputHeight}");
                latencyTimeoutStarted = null;
            }
            lastLatencyWait = frameLatencyHandle == 0 ? "None" : "Signaled";
            presentPending = false;
            return 0;
        }
        if (result != 0x102)
        {
            int error = Marshal.GetLastPInvokeError();
            lastLatencyWait = $"WaitErr-{result:X8}-{error}";
            return error > 0 && result == uint.MaxValue
                ? unchecked((int)0x80070000) | (error & 0xFFFF)
                : unchecked((int)0x80004005);
        }

        lastLatencyWait = "Timeout";
        presentPending = true;
        fullFramesRemaining = BufferCount;
        long now = Environment.TickCount64;
        latencyTimeoutStarted ??= now;
        if (now >= nextLatencyLog)
        {
            nextLatencyLog = now + 5000;
            log("SwapChainLatencyTimeout", $"out={outputWidth}x{outputHeight}");
        }
        ScheduleDeferredPresentRetry();
        return 1;
    }

    private void ScheduleDeferredPresentRetry()
    {
        if (disposed || onDeferredPresentReady == null || deferredPresentTimer != null) return;
        deferredPresentTimer = new Timer(_ =>
        {
            bool invoke;
            using (renderGate.EnterScope())
            {
                StopDeferredPresentRetry();
                invoke = !disposed && presentPending && !IsDisabled;
            }
            if (invoke) onDeferredPresentReady();
        }, null, DeferredPresentRetryMs, Timeout.Infinite);
    }

    private void StopDeferredPresentRetry()
    {
        deferredPresentTimer?.Dispose();
        deferredPresentTimer = null;
    }

    private int Present1(DxgiPresentParameters* presentParams, uint syncInterval = 0)
    {
        return ((delegate* unmanaged[Stdcall]<nint, uint, uint, DxgiPresentParameters*, int>)Slot(swapChain, 22))(
            swapChain, syncInterval, 0, presentParams);
    }

    private void CopyResource(nint dst, nint src) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, nint, void>)Slot(context, 47))(context, dst, src);

    private void CopySubresourceRegion(nint dst, uint dstX, uint dstY, nint src, D3D11Box* srcBox) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, uint, nint, uint, D3D11Box*, void>)Slot(context, 46))(
            context, dst, 0, dstX, dstY, 0, src, 0, srcBox);

    private void ReleaseSwapChainResources()
    {
        presentPending = false;
        ReleaseScaler();
        outputWidth = outputHeight = 0;
        scalingUnavailable = false;
        latestFrameInSwapChain = false;
        Release(ref backingTexture);
        Release(ref moveTexture);
        Release(ref blankProbeTexture);
        ClearSharedSlots();
        ReleaseOutputChain();
    }

    private void ReleaseOutputChain()
    {
        StopDeferredPresentRetry();
        latencyTimeoutStarted = null;
        nextLatencyLog = 0;
        lastLatencyWait = "None";
        presentPending = false;
        if (frameLatencyHandle != 0)
        {
            _ = CloseHandle(frameLatencyHandle);
            frameLatencyHandle = 0;
        }
        swapChainFlags = 0;
        if (!readStalled && swapChain != 0) bindSwapChain(0);
        Release(ref swapChain);
    }

    private void TearDownDevice()
    {
        hasFrame = false;
        lastPresentOccluded = false;
        fullFramesRemaining = 0;
        width = height = 0;
        lastScaleX = lastScaleY = 0;
        Array.Clear(dirtyHistory);
        ReleaseSwapChainResources();
        Release(ref factory);
        ClearContextState();
        Release(ref context);
        Release(ref device);
    }

    private void ClearContextState()
    {
        if (!readStalled && context != 0)
        {
            ((delegate* unmanaged[Stdcall]<nint, void>)Slot(context, 110))(context);
            ((delegate* unmanaged[Stdcall]<nint, void>)Slot(context, 111))(context);
        }
    }

    private static int CreateD3DDevice(int driverType, out nint outDevice, out nint outContext) =>
        D3D11CreateDevice(0, driverType, 0, CreateDeviceBgraSupport, null, 0, D3D11SdkVersion, out outDevice, out _, out outContext);

    private static D3D11Box ToBox(ConsoleFrameRegion region) => new()
    {
        Left = (uint)region.X,
        Top = (uint)region.Y,
        Front = 0,
        Right = (uint)(region.X + region.Width),
        Bottom = (uint)(region.Y + region.Height),
        Back = 1
    };

    private static nint Slot(nint instance, int index) => (*(nint**)instance)[index];

    private static int QueryInterface(nint instance, Guid* iid, nint* target) =>
        ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(instance, 0))(instance, iid, target);

    private static void Release(ref nint instance)
    {
        nint ptr = instance;
        if (ptr == 0) return;
        instance = 0;
        _ = ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(ptr, 2))(ptr);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DxgiSwapChainDesc1
    {
        public uint Width, Height, Format;
        public int Stereo;
        public uint SampleDescCount, SampleDescQuality, BufferUsage, BufferCount;
        public int Scaling, SwapEffect, AlphaMode;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DxgiPresentParameters
    {
        public uint DirtyRectsCount;
        public NativeRect* DirtyRects;
        public NativeRect* ScrollRect;
        public nint ScrollOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DxgiMatrix3x2F
    {
        public float M11, M12, M21, M22, M31, M32;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11Texture2DDesc
    {
        public uint Width, Height, MipLevels, ArraySize, Format;
        public uint SampleDescCount, SampleDescQuality, Usage, BindFlags, CPUAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11Box
    {
        public uint Left, Top, Front, Right, Bottom, Back;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11MappedSubresource
    {
        public void* Data;
        public uint RowPitch, DepthPitch;
    }

    [LibraryImport("d3d11.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int D3D11CreateDevice(
        nint pAdapter,
        int driverType,
        nint software,
        uint flags,
        uint* pFeatureLevels,
        uint featureLevels,
        uint sdkVersion,
        out nint ppDevice,
        out uint pFeatureLevel,
        out nint ppImmediateContext);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint WaitForSingleObject(nint handle, uint milliseconds);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CloseHandle(nint handle);
}
