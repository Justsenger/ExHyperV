using System.Diagnostics;
using ExHyperV.App.Backend;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using ExHyperV.App.Diagnostics;
using ExHyperV.App.Localization;
using WinRT;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.ConsoleIpc;
using ExHyperV.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI.Core;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

public sealed partial class ConsoleWindow
{
    private static readonly ConcurrentDictionary<Guid, long> lastGpuAdapterByVm = new();
    private static readonly Lock adapterCacheGate = new();
    private volatile ConsoleSwapChainRenderer? gpuRenderer;
    private ConsoleRenderWorker? renderWorker;
    private readonly object renderMetricsGate = new();
    private double renderDipWidth, renderDipHeight;
    private double renderViewportDipW, renderViewportDipH, renderRasterScale = 1.0;
    private int renderZoom;
    private bool renderFit, renderPreferExact;
    private float renderScaleX = 1f, renderScaleY = 1f;
    private int renderDispatchedWidth, renderDispatchedHeight;
    private long frameEpoch;
    private bool renderUiSwapChain;
    private ConsoleTransportKind renderPath;
    private WriteableBitmap? bitmap;
    private Stream? pixelStream;
    private long sequence;
    private long bitmapSequence;
    private ConsoleSwapChainRenderer? pendingResizeRenderer;
    private int pendingResizeSourceW, pendingResizeSourceH;
    private bool pendingResizeNotifyGpu, displaySizeUpdateQueued;
    private bool pointerOverSurface;
    private uint? capturedPointer;
    private ConsolePointerButton pressedButtons;
    private readonly ConsolePointerMovePacer pointerMovePacer = new();
    private readonly ConsoleRelativePointerPacer relativePointerPacer = new();
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? pointerMoveFlushTimer;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? relativeMoveFlushTimer;
    private readonly ConsoleTouchTracker touchTracker = new();
    private readonly DispatcherTimer touchHoldTimer = new() { Interval = TimeSpan.FromMilliseconds(ConsoleTouchTracker.DefaultHoldDelayMs) };
    private readonly DispatcherTimer relativeExitTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly DispatcherTimer resizeSettleTimer = new() { Interval = TimeSpan.FromMilliseconds(140) };
    private readonly DispatcherTimer resizeMaxHoldTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly DispatcherTimer resizeSafetyTimer = new() { Interval = TimeSpan.FromMilliseconds(1200) };
    private readonly DispatcherTimer switchSpinnerTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer blankFrameRevealTimer = new() { Interval = TimeSpan.FromMilliseconds(1000) };
    private volatile bool gateInitialBlankFrames;
    private IConsoleConnection? revealedConnection;
    private IConsoleConnection? blankRevealArmedConnection;
    private IConsoleConnection? blankRevealTimerSource;
    private long resizeFreezeToken;
    private volatile bool resizeFreezeActive;
    private volatile bool resizeNewFrameReceived;
    private bool immediateResizePending;
    private (int Width, int Height)? resizeTargetSize;
    private Microsoft.UI.Xaml.Media.Animation.Storyboard? resizeFadeStoryboard;
    private long switchFreezeToken;
    private bool switchFreezeActive;
    private (int Width, int Height)? switchPreservedSize;
    private Microsoft.UI.Xaml.Media.Animation.Storyboard? switchFadeStoryboard;
    private Microsoft.UI.Xaml.Media.Animation.Storyboard? switchOverlayFadeStoryboard;
    private ConsoleRelativeMouseHost? relativeMouseHost;
    private bool relativeMouseActive, relativeAutoSuppressed, guestLoggedIn;
    private int hiddenCursorMouseMoves;
    private long lastMouseClickTick;
    private long suppressAutoRelativeUntilTick;
    private bool keyboardCaptured;
    private ConsoleKeyboardHook? keyboardHook;
    private IConsoleInput? Input => active && view == View.Connected && sessionState.CanInput && Granted(ConsoleCapabilities.Input) ? connection?.Input : null;
    private bool CanRequestTakeover => !closing && active && view == View.Connected && confirmation == null &&
        sessionState.Allows(ConsoleCapabilities.Input) && !Granted(ConsoleCapabilities.Input) &&
        ConsoleBackend.GetDesktopControls(connection) is { CanTakeControl: true };

    private abstract class PendingTakeoverInput;
    private sealed class PendingTakeoverKey(ushort scanCode, bool extended, bool isPause) : PendingTakeoverInput
    {
        internal ushort ScanCode => scanCode;
        internal bool Extended => extended;
        internal bool IsPause => isPause;
        internal bool StillDown { get; set; } = true;
    }
    private sealed class PendingTakeoverButton(ushort downX, ushort downY, ConsolePointerButton button) : PendingTakeoverInput
    {
        internal ushort DownX { get; } = downX;
        internal ushort DownY { get; } = downY;
        internal ConsolePointerButton Button { get; } = button;
        internal bool StillDown { get; set; } = true;
        internal ushort UpX { get; set; } = downX;
        internal ushort UpY { get; set; } = downY;
    }
    private sealed class PendingTakeoverWheel(ushort x, ushort y, int delta, bool horizontal) : PendingTakeoverInput
    {
        internal ushort X => x;
        internal ushort Y => y;
        internal int Delta => delta;
        internal bool Horizontal => horizontal;
    }

    private readonly List<PendingTakeoverInput> pendingTakeoverInputs = [];
    private Task<bool>? activeTakeoverTask;

    private Task<bool> TryAcquireInputControlAsync() => activeTakeoverTask ??= RunTakeoverAsync();

    private async Task<bool> RunTakeoverAsync()
    {
        try
        {
            if (ConsoleBackend.GetDesktopControls(connection) is not { CanTakeControl: true } controls)
            {
                pendingTakeoverInputs.Clear();
                return false;
            }
            bool acquired = await controls.TakeControlAsync();
            if (closing || !active || view != View.Connected || connection != controls.Connection)
            {
                pendingTakeoverInputs.Clear();
                return false;
            }
            sessionState.UpdateGrant(ConsoleBackend.InspectExtension(connectedVmId));
            if (!acquired || Input is not { } liveInput)
            {
                pendingTakeoverInputs.Clear();
                ForgetInput();
                Render();
                return false;
            }

            rebindSessionChannels?.Invoke();
            Render();
            Surface.Focus(FocusState.Programmatic);
            keyboardCaptured = true;
            SyncLocks();
            SyncKeyboardHook();

            if (pendingTakeoverInputs.Count > 0)
            {
                var replay = pendingTakeoverInputs.ToArray();
                pendingTakeoverInputs.Clear();
                foreach (var item in replay)
                {
                    switch (item)
                    {
                        case PendingTakeoverKey k:
                            if (k.IsPause) liveInput.SendPause();
                            else
                            {
                                liveInput.SendKey(k.ScanCode, k.Extended, true);
                                if (!k.StillDown) liveInput.SendKey(k.ScanCode, k.Extended, false);
                            }
                            break;
                        case PendingTakeoverButton b:
                            liveInput.SendPointer(b.DownX, b.DownY, b.Button, true);
                            if (!b.StillDown) liveInput.SendPointer(b.UpX, b.UpY, b.Button, false);
                            break;
                        case PendingTakeoverWheel w:
                            int rem = w.Delta;
                            while (rem != 0)
                            {
                                short step = (short)Math.Clamp(rem, -120, 120);
                                if (!liveInput.SendPointer(w.X, w.Y, wheel: w.Horizontal ? (short)0 : step, horizontalWheel: w.Horizontal ? step : (short)0)) break;
                                rem -= step;
                            }
                            break;
                    }
                }
            }
            return true;
        }
        finally
        {
            activeTakeoverTask = null;
        }
    }

    private ConsoleSwapChainRenderer CreateRenderer()
    {
        ConsoleSwapChainRenderer? created = null;
        created = new(
            BindSwapChain,
            ReadCompositionScale,
            (name, detail) => AppDiagnostics.Write("Console", name, detail),
            onLateReadCompleted: () =>
            {
                if (closingToken.IsCancellationRequested) return;
                renderWorker?.Enqueue(() =>
                {
                    if (closingToken.IsCancellationRequested || closing) return;
                    if (ReferenceEquals(gpuRenderer, created) && created is { IsReadStalled: true })
                    {
                        created.Dispose();
                        gpuRenderer = CreateRenderer();
                        renderUiSwapChain = false;
                        sequence = 0;
                    }
                    frames?.NotifyStalledReadCompleted();
                });
            },
            onDeferredPresentReady: () =>
            {
                if (closingToken.IsCancellationRequested) return;
                renderWorker?.Enqueue(() =>
                {
                    if (closingToken.IsCancellationRequested || closing || !CanDisplay) return;
                    if (created != null && ReferenceEquals(gpuRenderer, created) && created.TryFlushPendingPresent())
                    {
                        if (Interlocked.Exchange(ref pendingDeferredFpsContent, 0) != 0)
                            RecordPresentedFrame();
                    }
                });
            });
        return created;
    }

    private (float X, float Y) ReadCompositionScale()
    {
        lock (renderMetricsGate) return (renderScaleX, renderScaleY);
    }

    private void UpdateCompositionScale()
    {
        float x = GpuScreen.CompositionScaleX, y = GpuScreen.CompositionScaleY;
        lock (renderMetricsGate)
        {
            if (x > 0) renderScaleX = x;
            if (y > 0) renderScaleY = y;
        }
    }

    private int BindSwapChain(nint chain)
    {
        if (closingToken.IsCancellationRequested) return 0;
        if (DispatcherQueue.HasThreadAccess) return SetSwapChain(chain);
        if (chain == 0)
            return DispatcherQueue.TryEnqueue(() => { if (!closingToken.IsCancellationRequested) SetSwapChain(0); })
                ? 0 : unchecked((int)0x80004005);

        var completion = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        Marshal.AddRef(chain);
        nint queuedChain = chain;
        try
        {
            if (!DispatcherQueue.TryEnqueue(() =>
            {
                nint owned = Interlocked.Exchange(ref queuedChain, 0);
                if (owned == 0) return;
                try
                {
                    if (!closingToken.IsCancellationRequested)
                        completion.TrySetResult(SetSwapChain(owned));
                }
                finally { Marshal.Release(owned); }
            })) return unchecked((int)0x80004005);

            if (completion.Task.Wait(250, closingToken)) return completion.Task.Result;
            AppDiagnostics.Write("Console", "SwapChainBindTimeout", "timeoutMs=250");
            return unchecked((int)0x800705B4);
        }
        catch (OperationCanceledException) { return 0; }
        finally
        {
            // Reclaim the queued reference if the dispatcher never ran the callback.
            nint pending = Interlocked.Exchange(ref queuedChain, 0);
            if (pending != 0) Marshal.Release(pending);
        }
    }

    private unsafe int SetSwapChain(nint chain)
    {
        Guid iid = new("63aad0b8-7c24-40ff-85a8-640d944cc325");
        int hr = ((IWinRTObject)GpuScreen).NativeObject.TryAs(iid, out nint native);
        if (hr >= 0)
        {
            try { hr = ((delegate* unmanaged[Stdcall]<nint, nint, int>)(*(nint**)native)[3])(native, chain); }
            finally { Marshal.Release(native); }
        }
        if (hr < 0) AppDiagnostics.Write("Console", "SwapChainBindFailed", $"hr=0x{hr:X8}");
        return hr;
    }

    private bool CanDisplay => !closing && view is (View.Connected or View.WaitingForFrame) && Granted(ConsoleCapabilities.Video);

    private void SetFrameSize(int width, int height)
    {
        if (liveSize == (width, height)) return;
        liveSize = (width, height);
        if (resizeFreezeActive || resizeTargetSize != null)
        {
            if (resizeTargetSize is not { } expected ||
                (Math.Abs(width - expected.Width) <= 8 && Math.Abs(height - expected.Height) <= 8))
            {
                resizeTargetSize = null;
                resizeSafetyTimer.Stop();
                if (resizeFreezeActive)
                {
                    AppDiagnostics.Write("Resize", "NewSizeArrived", $"size={width}x{height}");
                    resizeNewFrameReceived = true;
                    resizeSettleTimer.Stop();
                    resizeSettleTimer.Start();
                    resizeMaxHoldTimer.Stop();
                    resizeMaxHoldTimer.Start();
                }
            }
        }
        bool autoDynamic = ((IsEnhanced && DisplayModes == null) || SupportsDynamicExternalDisplay) && fixedSize == null;
        if (!autoDynamic && (UsesGuestDesktopScale || zoom == 0) && !manualWindowSize && !fullscreen && windowed.State == Microsoft.UI.Windowing.OverlappedPresenterState.Restored)
            FitWindowToAspect(width, height);
        else if (ShouldAutoResizeGuest() && ViewportNeedsGuestResize(width, height))
            ScheduleAutoGuestResize(resetAttempts: guestLoggedIn);
        SizeSurface();
        Render();
    }

    private (double DipWidth, double DipHeight) PrepareRenderTarget(int frameWidth, int frameHeight, out bool notifySize)
    {
        double dipWidth, dipHeight;
        long epoch;
        lock (renderMetricsGate)
        {
            epoch = frameEpoch;
            notifySize = renderDispatchedWidth != frameWidth || renderDispatchedHeight != frameHeight;
            if (notifySize)
            {
                renderDispatchedWidth = frameWidth;
                renderDispatchedHeight = frameHeight;
                if (renderViewportDipW > 0 && renderViewportDipH > 0)
                {
                    (renderDipWidth, renderDipHeight) = ConsoleDisplayPolicy.ComputeSurfaceDipSize(
                        frameWidth, frameHeight, renderViewportDipW, renderViewportDipH,
                        renderRasterScale, renderZoom, renderFit, renderPreferExact);
                }
            }
            dipWidth = renderDipWidth > 0 ? renderDipWidth : frameWidth;
            dipHeight = renderDipHeight > 0 ? renderDipHeight : frameHeight;
        }
        if (notifySize) DispatcherQueue.TryEnqueue(() =>
        {
            if (closing || view is not (View.Connected or View.WaitingForFrame)) return;
            lock (renderMetricsGate) if (epoch != frameEpoch) return;
            SetFrameSize(frameWidth, frameHeight);
        });
        return (dipWidth, dipHeight);
    }

    private void ShowFrame(IConsoleConnection source, ConsoleFrame frame, ConsoleFrameDamage damage)
    {
        if (source != connection || !CanDisplay) return;
        var (dipWidth, dipHeight) = PrepareRenderTarget(frame.Width, frame.Height, out bool sizeChanged);
        if (sizeChanged || sequence != damage.BaseSequence || renderPath == ConsoleTransportKind.GpuShared)
            damage = ConsoleFrameDamage.FullFrame;
        if (renderPath != ConsoleTransportKind.CpuShared)
        {
            renderPath = ConsoleTransportKind.CpuShared;
            if (sessionState.ActiveBackend == ConsoleBackendIds.External)
                DispatcherQueue.TryEnqueue(() => { if (!closing) SetPath(ConsoleTransportKind.CpuShared); });
        }
        gpuRenderer ??= CreateRenderer();
        if (!gpuRenderer.IsDisabled && gpuRenderer.TryPresent(frame, damage, dipWidth, dipHeight))
        {
            if (!gpuRenderer.IsPresentPending)
            {
                if (!frame.IsRefinement || Interlocked.Exchange(ref pendingDeferredFpsContent, 0) != 0)
                    RecordPresentedFrame();
            }
            else if (!frame.IsRefinement)
            {
                Volatile.Write(ref pendingDeferredFpsContent, 1);
            }
            NotifyResizeFrameActivity();
            if (!renderUiSwapChain)
            {
                renderUiSwapChain = true;
                DispatcherQueue.TryEnqueue(() => AttachSwapChainSurface(source));
            }
            if (view == View.WaitingForFrame && !ReferenceEquals(revealedConnection, source))
            {
                bool isBlank = gateInitialBlankFrames &&
                    ConsoleDisplayPolicy.IsTransitionalBlankFrame(frame.Width, frame.Height, frame.Stride, frame.Pixels);
                TryScheduleFirstFrameReveal(source, isBlank);
            }
        }
        else
        {
            renderUiSwapChain = false;
            bool isBlank = gateInitialBlankFrames && view == View.WaitingForFrame &&
                ConsoleDisplayPolicy.IsTransitionalBlankFrame(frame.Width, frame.Height, frame.Stride, frame.Pixels);
            var retained = frame.Retain();
            if (!DispatcherQueue.TryEnqueue(() =>
            {
                using (retained)
                {
                    if (source != connection || !CanDisplay) return;
                    ShowBitmapFallback(retained, damage);
                    if (isBlank) ArmBlankFrameRevealTimer(source);
                    else RevealFirstFrameFor(source);
                }
            }))
                retained.Dispose();
        }
        sequence = frame.Sequence;
    }

    private ConsoleGpuPresentResult ShowGpuFrame(Guid vmId, IConsoleConnection source, ConsoleGpuFrame frame)
    {
        if (source != connection || !CanDisplay)
        {
            gpuRenderer ??= CreateRenderer();
            return gpuRenderer.ReturnUndisplayed(frame) ? ConsoleGpuPresentResult.Presented : ConsoleGpuPresentResult.TransientFailure;
        }
        var (dipWidth, dipHeight) = PrepareRenderTarget(frame.Width, frame.Height, out _);
        gpuRenderer ??= CreateRenderer();
        var result = gpuRenderer.TryPresent(frame, dipWidth, dipHeight);
        if (result != ConsoleGpuPresentResult.Presented) return result;
        if (frame.AdapterLuid != 0 &&
            (!lastGpuAdapterByVm.TryGetValue(vmId, out long known) || known != frame.AdapterLuid))
        {
            lock (adapterCacheGate)
            {
                if (lastGpuAdapterByVm.Count >= 64 && !lastGpuAdapterByVm.ContainsKey(vmId))
                    lastGpuAdapterByVm.TryRemove(lastGpuAdapterByVm.First().Key, out _);
                lastGpuAdapterByVm[vmId] = frame.AdapterLuid;
            }
        }
        if (!gpuRenderer.IsPresentPending)
        {
            if (!frame.IsRefinement || Interlocked.Exchange(ref pendingDeferredFpsContent, 0) != 0)
                RecordPresentedFrame();
        }
        else if (!frame.IsRefinement)
        {
            Volatile.Write(ref pendingDeferredFpsContent, 1);
        }
        NotifyResizeFrameActivity();
        if (!renderUiSwapChain)
        {
            renderUiSwapChain = true;
            DispatcherQueue.TryEnqueue(() => AttachSwapChainSurface(source));
        }
        if (view == View.WaitingForFrame && !ReferenceEquals(revealedConnection, source))
        {
            bool isBlank = gateInitialBlankFrames && gpuRenderer.IsBackingTransitionalBlank();
            TryScheduleFirstFrameReveal(source, isBlank);
        }
        sequence = 0;
        if (renderPath != ConsoleTransportKind.GpuShared)
        {
            renderPath = ConsoleTransportKind.GpuShared;
            DispatcherQueue.TryEnqueue(() => { if (!closing) SetPath(ConsoleTransportKind.GpuShared); });
        }
        return result;
    }

    private void AttachSwapChainSurface(IConsoleConnection source)
    {
        if (source != connection || !CanDisplay) return;
        GpuScreen.Visibility = Visibility.Visible;
        Screen.Visibility = Visibility.Collapsed;
        Screen.Source = null;
        pixelStream?.Dispose();
        pixelStream = null;
        bitmap = null;
        bitmapSequence = 0;
    }

    private void TryScheduleFirstFrameReveal(IConsoleConnection source, bool isBlank)
    {
        if (view != View.WaitingForFrame || ReferenceEquals(revealedConnection, source)) return;
        if (isBlank)
        {
            if (!ReferenceEquals(blankRevealArmedConnection, source))
            {
                blankRevealArmedConnection = source;
                AppDiagnostics.Write("Console", "BlankFirstFrameHeld", $"vmId={vm.Id:D} path={renderPath}");
                DispatcherQueue.TryEnqueue(() => ArmBlankFrameRevealTimer(source));
            }
            return;
        }
        revealedConnection = source;
        DispatcherQueue.TryEnqueue(() => RevealFirstFrameFor(source));
    }

    private void ArmBlankFrameRevealTimer(IConsoleConnection source)
    {
        if (closing || source != connection || view != View.WaitingForFrame) return;
        if (ReferenceEquals(blankRevealTimerSource, source) && blankFrameRevealTimer.IsEnabled) return;
        blankRevealTimerSource = source;
        blankFrameRevealTimer.Stop();
        blankFrameRevealTimer.Start();
    }

    private void OnBlankFrameRevealTick()
    {
        blankFrameRevealTimer.Stop();
        var source = blankRevealTimerSource;
        blankRevealTimerSource = null;
        if (closing || source == null || source != connection || view != View.WaitingForFrame) return;
        AppDiagnostics.Write("Console", "BlankFirstFrameTimeoutReveal", $"vmId={vm.Id:D} path={renderPath}");
        RevealFirstFrame();
    }

    private void RevealFirstFrameFor(IConsoleConnection source)
    {
        if (closing || source != connection || view != View.WaitingForFrame) return;
        blankFrameRevealTimer.Stop();
        blankRevealTimerSource = null;
        RevealFirstFrame();
    }

    private void RevealFirstFrame()
    {
        if (view != View.WaitingForFrame) return;
        blankFrameRevealTimer.Stop();
        blankRevealTimerSource = null;
        switchSpinnerTimer.Stop();
        SetView(View.Connected);
        if (SupportsDynamicExternalDisplay || UsesLocalDesktopScale)
        {
            if (fixedSize == null) ScheduleAutoGuestResize(immediate: true);
            else RestoreGuestSizeIfNeeded();
        }
        else if (liveSize is { } firstLive)
        {
            bool autoDynamic = IsEnhanced && DisplayModes == null && fixedSize == null;
            if (!autoDynamic && (UsesGuestDesktopScale || zoom == 0) && !manualWindowSize && !fullscreen &&
                windowed.State == Microsoft.UI.Windowing.OverlappedPresenterState.Restored)
            {
                FitWindowToAspect(firstLive.Width, firstLive.Height);
            }
            else if (ShouldAutoResizeGuest() && ViewportNeedsGuestResize(firstLive.Width, firstLive.Height))
            {
                ScheduleAutoGuestResize(immediate: true);
            }
            SizeSurface();
        }
        RevealSwitchTarget();
        if (connectRequestedAt != 0)
        {
            var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(connectRequestedAt);
            uint codecMask = connection is HvRdpConsoleConnection hvrdp ? hvrdp.GfxCodecMask : 0u;
            string codecDetail = codecMask != 0 ? $" codecs=0x{codecMask:X2}" : string.Empty;
            AppDiagnostics.Write("Console", "FirstFrameDisplayed", $"vmId={vm.Id:D} elapsedMs={elapsed.TotalMilliseconds:F0} path={renderPath}{codecDetail}");
            connectRequestedAt = 0;
        }
        UpdateCursor();
        FocusGuestSurface();
    }

    private void SetPath(ConsoleTransportKind path)
    {
        if (sessionState.Transport == path) return;
        sessionState.SetTransport(path);
        AppDiagnostics.Write("Console", "TransportChanged", $"vmId={vm.Id:D} path={path}");
        Render();
    }

    private void OnCpuRequested()
    {
        AppDiagnostics.Write("Console", "GpuFallbackToCpu",
            $"vmId={vm.Id:D} prevPath={renderPath} lastHr=0x{(gpuRenderer?.LastSharedPresentHr ?? 0):X8}");
        void DetachOnRenderThread()
        {
            if (!renderUiSwapChain && renderPath == ConsoleTransportKind.CpuShared) return;
            gpuRenderer?.DetachSharedInputs();
            sequence = 0;
            renderPath = ConsoleTransportKind.CpuShared;
        }
        if (renderWorker?.IsCurrentThread == true || renderWorker?.Enqueue(DetachOnRenderThread) != true)
            DetachOnRenderThread();
        if (DispatcherQueue.HasThreadAccess) SetPath(ConsoleTransportKind.CpuShared);
        else DispatcherQueue.TryEnqueue(() => { if (!closing) SetPath(ConsoleTransportKind.CpuShared); });
    }

    private void ShowBitmapFallback(ConsoleFrame frame, ConsoleFrameDamage damage)
    {
        GpuScreen.Visibility = Visibility.Collapsed;
        Screen.Visibility = Visibility.Visible;

        bool newBitmap = bitmap == null || bitmap.PixelWidth != frame.Width || bitmap.PixelHeight != frame.Height;
        if (newBitmap)
        {
            pixelStream?.Dispose();
            bitmap = new WriteableBitmap(frame.Width, frame.Height);
            pixelStream = bitmap.PixelBuffer.AsStream();
        }

        ConsoleFrameRegion[] dirty = newBitmap || damage.Full || bitmapSequence != damage.BaseSequence
            ? [new(0, 0, frame.Width, frame.Height)] : [.. damage.Dirty, .. damage.Moves.Select(move => move.Destination)];
        foreach (var region in dirty)
        {
            var dest = pixelStream!;
            int pitch = frame.Width * 4, count = region.Width * 4;
            if (pitch == frame.Stride && count == pitch)
            {
                dest.Position = region.Y * pitch;
                dest.Write(frame.Pixels.Slice(region.Y * pitch, region.Height * pitch));
            }
            else
            {
                for (int y = region.Y; y < region.Y + region.Height; y++)
                {
                    dest.Position = y * pitch + region.X * 4;
                    dest.Write(frame.Pixels.Slice(y * frame.Stride + region.X * 4, count));
                }
            }
        }
        if (dirty.Length != 0) bitmap!.Invalidate();

        if (!ReferenceEquals(Screen.Source, bitmap)) Screen.Source = bitmap;
        bitmapSequence = frame.Sequence;
        if (!frame.IsRefinement) RecordPresentedFrame();
    }

    private int pendingDeferredFpsContent;

    private void ClearFrame()
    {
        Volatile.Write(ref pendingDeferredFpsContent, 0);
        ResetPointerPacers();
        blankFrameRevealTimer.Stop();
        blankRevealTimerSource = null;
        GpuScreen.Visibility = Visibility.Collapsed;
        Screen.Visibility = Visibility.Collapsed;
        Screen.Source = null;
        pixelStream?.Dispose();
        pixelStream = null;
        bitmap = null;
        bitmapSequence = 0;
        liveSize = null;
        lock (renderMetricsGate)
        {
            pendingResizeRenderer = null;
            pendingResizeNotifyGpu = false;
            frameEpoch++;
            renderDispatchedWidth = 0;
            renderDispatchedHeight = 0;
        }
        void ResetRenderer()
        {
            renderUiSwapChain = false;
            revealedConnection = null;
            blankRevealArmedConnection = null;
            sequence = 0;
            renderPath = ConsoleTransportKind.Unknown;
            gpuRenderer?.Clear();
        }
        if (renderWorker?.Enqueue(ResetRenderer) != true) ResetRenderer();
    }

    private void DisposeDisplay()
    {
        closingCts.Cancel();
        ResetPointerPacers();
        if (pointerMoveFlushTimer != null)
        {
            pointerMoveFlushTimer.Tick -= OnPointerMoveFlushTick;
            pointerMoveFlushTimer = null;
        }
        if (relativeMoveFlushTimer != null)
        {
            relativeMoveFlushTimer.Tick -= OnRelativeMoveFlushTick;
            relativeMoveFlushTimer = null;
        }
        touchHoldTimer.Stop();
        touchTracker.Reset();
        relativeExitTimer.Stop();
        relativeMouseActive = false;
        relativeMouseHost?.Dispose();
        relativeMouseHost = null;
        keyboardHook?.Dispose();
        keyboardHook = null;
        ClearFrame();
        var worker = renderWorker;
        renderWorker = null;
        void DisposeRenderer()
        {
            gpuRenderer?.Dispose();
            gpuRenderer = null;
        }
        if (worker != null) worker.DisposeWith(DisposeRenderer);
        else DisposeRenderer();
    }

    private void OnGpuScreenScaleChanged(SwapChainPanel sender, object args)
    {
        if (!closing) { UpdateCompositionScale(); SizeSurface(); ScheduleAutoGuestResize(); }
    }

    private void OnViewportSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (Viewport.ActualWidth > 0 && Viewport.ActualHeight > 0) viewportReady = true;
        SizeSurface();
        if (verifyFit && Viewport.ActualWidth > 0 && Viewport.ActualHeight > 0)
        {
            verifyFit = false;
            FitWindowToAspect();
        }
        else
        {
            bool immediate = immediateResizePending;
            immediateResizePending = false;
            ScheduleAutoGuestResize(immediate: immediate);
        }
    }

    private bool SupportsDynamicExternalDisplay => sessionState.ActiveBackend == ConsoleBackendIds.External &&
        ConsoleBackend.GetDesktopControls(connection) is { CanDynamicDisplay: true };

    private bool UsesGuestDesktopScale => IsEnhanced || SupportsDynamicExternalDisplay;
    private bool UsesLocalDesktopScale => IsEnhanced &&
        connection?.Video is IConsoleDesktopScaleSource { RequiresLocalDesktopScale: true };

    private (int Width, int Height, uint Scale) GuestTarget(int width, int height) =>
        ConsoleDisplayPolicy.GuestDisplayTarget(width, height, EffectiveDesktopScale(width), UsesLocalDesktopScale);

    private bool CanAutoResizeExternal => !closing && view == View.Connected && SupportsDynamicExternalDisplay &&
        CanChangeDisplay && ConsoleBackend.GetDesktopControls(connection) is { HasControl: true } && fixedSize == null;

    private bool TryGetTargetGuestPixelSize(out int width, out int height)
    {
        if (!TryGetViewportPixelSize(out width, out height)) return false;
        if (SupportsDynamicExternalDisplay)
        {
            (int Width, int Height)[] presets;
            try { presets = DisplayModes?.GetModes().Select(mode => (mode.Width, mode.Height)).ToArray() ?? []; }
            catch (Exception) { presets = []; }
            int maxW = presets.Length == 0 ? 3840 : presets.Max(mode => mode.Width);
            int maxH = presets.Length == 0 ? 2160 : presets.Max(mode => mode.Height);
            if (fullscreen && DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest) is { } display)
            {
                var bounds = display.OuterBounds;
                double scale = HostScaleFactor();
                if (Math.Abs(Math.Round(Viewport.ActualWidth * scale) - bounds.Width) <= 4 &&
                    Math.Abs(Math.Round(Viewport.ActualHeight * scale) - bounds.Height) <= 4)
                    (width, height) = (bounds.Width, bounds.Height);
            }
            (width, height) = ConsoleDisplayPolicy.ComputeDynamicDisplaySize(width, height, maxW, maxH);
            (width, height) = ConsoleDisplayPolicy.SnapDynamicDisplaySize(width, height, presets, maxWidth: maxW, maxHeight: maxH);
        }
        return true;
    }

    private bool ShouldAutoResizeGuest() => CanAutoResizeExternal ||
        !closing && view == View.Connected && IsEnhanced && CanChangeDisplay && DisplayModes == null &&
        connection?.Video?.SupportsResize == true &&
        fixedSize == null;

    private bool TryGetViewportPixelSize(out int width, out int height)
    {
        width = height = 0;
        return Root.XamlRoot is not null &&
            ConsoleDisplayPolicy.TryComputeViewportPixelSize(Viewport.ActualWidth, Viewport.ActualHeight, HostScaleFactor(), out width, out height);
    }

    private bool ViewportNeedsGuestResize(int frameW, int frameH)
    {
        if (!TryGetTargetGuestPixelSize(out int width, out int height)) return false;
        var target = GuestTarget(width, height);
        return Math.Abs(frameW - target.Width) > 4 || Math.Abs(frameH - target.Height) > 4 ||
            appliedGuestScale != target.Scale;
    }

    private void ScheduleAutoGuestResize(bool resetAttempts = true, bool immediate = false, int? delayMs = null)
    {
        if (!ShouldAutoResizeGuest())
        {
            autoResizeTimer.Stop();
            return;
        }
        if (resetAttempts) autoResizeAttempts = 0;
        autoResizeTimer.Stop();
        if (immediate)
        {
            OnAutoResizeTick();
            return;
        }
        autoResizeTimer.Interval = TimeSpan.FromMilliseconds(delayMs ?? (SupportsDynamicExternalDisplay ? 350 : 220));
        autoResizeTimer.Start();
    }

    private void OnAutoResizeTick() => _ = UiEvent.RunAsync(OnAutoResizeTickAsync, Notify);

    private async Task OnAutoResizeTickAsync()
    {
        autoResizeTimer.Stop();
        if (SupportsDynamicExternalDisplay)
        {
            if (!CanAutoResizeExternal || !TryGetTargetGuestPixelSize(out int w, out int h)) return;
            uint scale = EffectiveDesktopScale(w);
            bool matches = LiveSizeMatches(w, h);
            if (matches && appliedGuestScale == scale) return;
            if (!matches) SuppressAutoRelativeMouse(1500);
            EnqueueExternalDisplayResize(connection!, matches ? 0 : w, matches ? 0 : h, scale, dynamic: true, userInitiated: false);
            return;
        }
        if (!ShouldAutoResizeGuest() || !TryGetViewportPixelSize(out int viewportW, out int viewportH)) return;
        var (targetW, targetH, targetScale) = GuestTarget(viewportW, viewportH);
        if (liveSize is { } live && Math.Abs(live.Width - targetW) <= 4 && Math.Abs(live.Height - targetH) <= 4 &&
            appliedGuestScale == targetScale)
            return;
        userResizePending = false;
        var source = connection;
        // 仅在已完成登录且首次发送时抓取冻结帧；重连/通道尚未就绪的重试阶段避免每 400ms 反复回读 GPU 帧并闪烁遮罩。
        bool useFreeze = guestLoggedIn && autoResizeAttempts == 0;
        long token = 0;
        if (useFreeze)
        {
            token = await EnsureResizeFreezeVisibleAsync(source, targetW, targetH);
            if (closing || token != resizeFreezeToken || source != connection || !ShouldAutoResizeGuest() ||
                !TryGetViewportPixelSize(out int latestW, out int latestH))
            {
                if (token == resizeFreezeToken) ClearResizeFreeze();
                return;
            }
            (targetW, targetH, targetScale) = GuestTarget(latestW, latestH);
            if (liveSize is { } curLive && Math.Abs(curLive.Width - targetW) <= 4 && Math.Abs(curLive.Height - targetH) <= 4 &&
                appliedGuestScale == targetScale)
            {
                ClearResizeFreeze();
                return;
            }
        }
        resizeTargetSize = (targetW, targetH);
        SuppressAutoRelativeMouse(1500);
        AppDiagnostics.Write("Resize", "SendResize", $"target={targetW}x{targetH} scale={targetScale} freezeActive={resizeFreezeActive}");
        if (connection?.Video?.Resize(targetW, targetH, targetScale) == true)
        {
            bool scaleChanged = appliedGuestScale != targetScale;
            appliedGuestScale = targetScale;
            if (scaleChanged) UpdateCursor();
            return;
        }
        if (useFreeze && token == resizeFreezeToken) ClearResizeFreeze();
        else resizeTargetSize = null;
        if (++autoResizeAttempts < 6)
        {
            autoResizeTimer.Interval = TimeSpan.FromMilliseconds(400);
            autoResizeTimer.Start();
            return;
        }
        autoResizeTimer.Interval = TimeSpan.FromMilliseconds(220);
    }

    private async Task<long> EnsureResizeFreezeVisibleAsync(IConsoleConnection? source, int targetW, int targetH)
    {
        long token = ++resizeFreezeToken;
        if (!CanDisplay || !IsEnhanced || fixedSize != null || liveSize is not { } cur) return token;
        if (Math.Abs(cur.Width - targetW) <= 4 && Math.Abs(cur.Height - targetH) <= 4) return token;
        resizeTargetSize = (targetW, targetH);
        resizeNewFrameReceived = false;
        resizeSettleTimer.Stop();
        resizeMaxHoldTimer.Stop();
        resizeSafetyTimer.Stop();
        resizeSafetyTimer.Start();
        if (resizeFadeStoryboard != null)
        {
            resizeFadeStoryboard.Stop();
            resizeFadeStoryboard = null;
        }
        if (resizeFreezeActive && ResizeFreeze.Visibility == Visibility.Visible)
        {
            ResizeFreeze.Opacity = 1.0;
            return token;
        }
        try
        {
            using var frame = await CaptureFrameAsync(source);
            if (frame == null || closing || token != resizeFreezeToken || source != connection || resizeTargetSize == null)
                return token;
            int w = frame.Width, h = frame.Height;
            var wb = new WriteableBitmap(w, h);
            using (var stream = wb.PixelBuffer.AsStream())
            {
                if (frame.Stride == w * 4)
                    stream.Write(frame.Pixels);
                else
                {
                    for (int y = 0; y < h; y++)
                        stream.Write(frame.Pixels.Slice(y * frame.Stride, w * 4));
                }
            }
            wb.Invalidate();
            if (closing || token != resizeFreezeToken || source != connection || resizeTargetSize == null)
                return token;
            ResizeFreeze.Source = wb;
            ResizeFreeze.Opacity = 1.0;
            ResizeFreeze.Visibility = Visibility.Visible;
            resizeFreezeActive = true;
            AppDiagnostics.Write("Resize", "FreezeShown", $"captured={w}x{h} target={targetW}x{targetH}");
        }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException) AppDiagnostics.FailureOnce("Resize", "FreezeCaptureFailed", ex, TraceEventType.Warning);
        }
        return token;
    }

    private void NotifyResizeFrameActivity()
    {
        if (!resizeFreezeActive || !resizeNewFrameReceived) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (closing || !resizeFreezeActive || !resizeNewFrameReceived) return;
            resizeSettleTimer.Stop();
            resizeSettleTimer.Start();
        });
    }

    private void FadeOutResizeFreeze()
    {
        resizeSettleTimer.Stop();
        resizeMaxHoldTimer.Stop();
        resizeSafetyTimer.Stop();
        resizeNewFrameReceived = false;
        resizeTargetSize = null;
        if (!resizeFreezeActive || ResizeFreeze.Visibility != Visibility.Visible)
        {
            ClearResizeFreeze();
            return;
        }
        AppDiagnostics.Write("Resize", "FadeOut", $"live={liveSize?.Width}x{liveSize?.Height}");
        if (resizeFadeStoryboard != null)
        {
            resizeFadeStoryboard.Stop();
            resizeFadeStoryboard = null;
        }
        long token = ++resizeFreezeToken;
        var anim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = ResizeFreeze.Opacity,
            To = 0.0,
            Duration = new Duration(TimeSpan.FromMilliseconds(120)),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase
            {
                EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut
            }
        };
        var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        sb.Children.Add(anim);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(anim, ResizeFreeze);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(anim, "Opacity");
        sb.Completed += (_, _) =>
        {
            if (token != resizeFreezeToken) return;
            ClearResizeFreeze();
        };
        resizeFadeStoryboard = sb;
        sb.Begin();
    }

    private void ClearResizeFreeze()
    {
        resizeFreezeToken++;
        resizeSettleTimer.Stop();
        resizeMaxHoldTimer.Stop();
        resizeSafetyTimer.Stop();
        resizeNewFrameReceived = false;
        resizeTargetSize = null;
        resizeFreezeActive = false;
        if (resizeFadeStoryboard != null)
        {
            resizeFadeStoryboard.Stop();
            resizeFadeStoryboard = null;
        }
        if (ResizeFreeze != null)
        {
            ResizeFreeze.Visibility = Visibility.Collapsed;
            ResizeFreeze.Opacity = 1.0;
            ResizeFreeze.Source = null;
        }
    }

    private static WriteableBitmap BuildFreezeBitmap(ConsoleFrame frame)
    {
        int w = frame.Width, h = frame.Height;
        var wb = new WriteableBitmap(w, h);
        using var stream = wb.PixelBuffer.AsStream();
        if (frame.Stride == w * 4)
            stream.Write(frame.Pixels);
        else
        {
            for (int y = 0; y < h; y++)
                stream.Write(frame.Pixels.Slice(y * frame.Stride, w * 4));
        }
        wb.Invalidate();
        return wb;
    }

    private async Task<bool> CaptureSwitchFreezeAsync(IConsoleConnection? source, long token)
    {
        if (closing || source == null || !CanDisplay || liveSize == null) return false;
        try
        {
            using var frame = await CaptureFrameAsync(source).WaitAsync(TimeSpan.FromMilliseconds(120), closingToken);
            if (frame == null || closing || token != switchFreezeToken || source != connection) return false;
            var wb = BuildFreezeBitmap(frame);
            if (closing || token != switchFreezeToken || source != connection) return false;
            ShowSwitchFreeze(wb);
            return true;
        }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException) AppDiagnostics.FailureOnce("Resize", "SwitchFreezeFailed", ex, TraceEventType.Warning);
            return false;
        }
    }

    private void ShowSwitchFreeze(WriteableBitmap bitmapImage)
    {
        if (closing || SwitchFreezeHost == null || SwitchFreeze == null) return;
        if (switchFadeStoryboard != null)
        {
            switchFadeStoryboard.Stop();
            switchFadeStoryboard = null;
        }
        if (switchOverlayFadeStoryboard != null)
        {
            switchOverlayFadeStoryboard.Stop();
            switchOverlayFadeStoryboard = null;
        }
        if (SwitchSpinner != null) SwitchSpinner.IsActive = false;
        if (SwitchOverlay != null)
        {
            SwitchOverlay.Visibility = Visibility.Collapsed;
            SwitchOverlay.Opacity = 0.0;
        }
        SwitchFreeze.Source = bitmapImage;
        SwitchFreezeHost.Opacity = 1.0;
        SwitchFreezeHost.Visibility = Visibility.Visible;
        switchFreezeActive = true;
        switchSpinnerTimer.Stop();
        switchSpinnerTimer.Start();
    }

    private void OnSwitchSpinnerTick()
    {
        switchSpinnerTimer.Stop();
        if (closing || !switchFreezeActive || view is not (View.Connecting or View.WaitingForFrame) ||
            SwitchOverlay == null || SwitchSpinner == null) return;
        SwitchConnectingText.Text = L10n.Get("Console_Connecting");
        if (switchOverlayFadeStoryboard != null)
        {
            switchOverlayFadeStoryboard.Stop();
            switchOverlayFadeStoryboard = null;
        }
        SwitchSpinner.IsActive = true;
        SwitchOverlay.Opacity = 0.0;
        SwitchOverlay.Visibility = Visibility.Visible;
        var anim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = 0.0,
            To = 1.0,
            Duration = new Duration(TimeSpan.FromMilliseconds(120)),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase
            {
                EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut
            }
        };
        var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        sb.Children.Add(anim);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(anim, SwitchOverlay);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(anim, "Opacity");
        switchOverlayFadeStoryboard = sb;
        sb.Begin();
    }

    private void RevealSwitchTarget()
    {
        switchSpinnerTimer.Stop();
        if (!switchFreezeActive)
        {
            ClearSwitchFreeze();
            return;
        }
        // Commit the first desktop frame underneath the frozen picture.
        long fadeToken = switchFreezeToken;
        if (!DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!closing && fadeToken == switchFreezeToken)
                FadeOutSwitchFreeze();
        }))
            FadeOutSwitchFreeze();
    }

    private void FadeOutSwitchFreeze()
    {
        switchSpinnerTimer.Stop();
        if (!switchFreezeActive || SwitchFreezeHost == null || SwitchFreezeHost.Visibility != Visibility.Visible)
        {
            ClearSwitchFreeze();
            return;
        }
        if (switchOverlayFadeStoryboard != null)
        {
            double currentOverlayOpacity = SwitchOverlay?.Opacity ?? 1.0;
            switchOverlayFadeStoryboard.Stop();
            switchOverlayFadeStoryboard = null;
            if (SwitchOverlay != null) SwitchOverlay.Opacity = currentOverlayOpacity;
        }
        if (switchFadeStoryboard != null)
        {
            switchFadeStoryboard.Stop();
            switchFadeStoryboard = null;
        }
        long token = ++switchFreezeToken;
        var anim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = SwitchFreezeHost.Opacity,
            To = 0.0,
            Duration = new Duration(TimeSpan.FromMilliseconds(140)),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase
            {
                EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut
            }
        };
        var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        sb.Children.Add(anim);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(anim, SwitchFreezeHost);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(anim, "Opacity");
        sb.Completed += (_, _) =>
        {
            if (token != switchFreezeToken) return;
            ClearSwitchFreeze();
        };
        switchFadeStoryboard = sb;
        sb.Begin();
    }

    private void ClearSwitchFreeze()
    {
        switchFreezeToken++;
        switchSpinnerTimer.Stop();
        switchFreezeActive = false;
        switchPreservedSize = null;
        if (switchOverlayFadeStoryboard != null)
        {
            switchOverlayFadeStoryboard.Stop();
            switchOverlayFadeStoryboard = null;
        }
        if (switchFadeStoryboard != null)
        {
            switchFadeStoryboard.Stop();
            switchFadeStoryboard = null;
        }
        if (SwitchSpinner != null)
            SwitchSpinner.IsActive = false;
        if (SwitchOverlay != null)
        {
            SwitchOverlay.Visibility = Visibility.Collapsed;
            SwitchOverlay.Opacity = 0.0;
        }
        if (SwitchFreezeHost != null)
        {
            SwitchFreezeHost.Visibility = Visibility.Collapsed;
            SwitchFreezeHost.Opacity = 1.0;
        }
        if (SwitchFreeze != null)
            SwitchFreeze.Source = null;
    }

    private bool LiveSizeMatches(int width, int height) => liveSize is { } live &&
        Math.Abs(live.Width - width) <= 4 && Math.Abs(live.Height - height) <= 4;

    private long externalResizeGeneration;
    private bool externalResizeInFlight;
    private (IConsoleConnection Source, int Width, int Height, uint Scale, bool Dynamic, bool UserInitiated)? externalPendingResize;

    private void EnqueueExternalDisplayResize(IConsoleConnection source, int width, int height, uint scale, bool dynamic, bool userInitiated)
    {
        if (externalPendingResize is { UserInitiated: true } pending && pending.Source == source)
        {
            if (!userInitiated) return;
            if (width == 0 && pending.Width != 0)
            {
                // Apply a newer scale together with the queued resolution choice.
                width = pending.Width;
                height = pending.Height;
                dynamic = pending.Dynamic;
                scale = EffectiveDesktopScale(width);
            }
        }
        externalPendingResize = (source, width, height, scale, dynamic, userInitiated);
        if (!externalResizeInFlight) _ = DrainExternalDisplayResizesAsync();
    }

    private async Task DrainExternalDisplayResizesAsync()
    {
        externalResizeInFlight = true;
        try
        {
            while (externalPendingResize is { } req)
            {
                externalPendingResize = null;
                long generation = externalResizeGeneration;
                if (closing || req.Source != connection ||
                    ConsoleBackend.GetDesktopControls(req.Source) is not { CanDynamicDisplay: true, HasControl: true } controls ||
                    (!req.UserInitiated && req.Dynamic && fixedSize != null)) continue;
                bool dynamic = req.Width == 0 ? fixedSize == null : req.Dynamic;
                bool wasFullscreen = fullscreen;
                ConsoleDisplayModeResult result;
                try { result = await controls.ResizeDisplayAsync(req.Width, req.Height, req.Scale, dynamic); }
                catch (Exception ex)
                {
                    if (ex is not OperationCanceledException) AppDiagnostics.FailureOnce("Resize", "DisplayRequestFailed", ex, TraceEventType.Warning);
                    result = new(false, null);
                }

                string activeMode = result.ActiveMode is { } mode ? $"{mode.Width}x{mode.Height}" : "none";
                AppDiagnostics.Write("Resize", "ExternalResize", $"target={req.Width}x{req.Height} scale={req.Scale} dynamic={dynamic} fullscreen={wasFullscreen} accepted={result.Accepted} active={activeMode}");
                if (closing || generation != externalResizeGeneration || req.Source != connection || !controls.HasControl) continue;
                if (result.Accepted)
                {
                    if (req.Scale >= 100) appliedGuestScale = req.Scale;
                    if (result.ActiveMode is { } applied)
                    {
                        requestedSize = (applied.Width, applied.Height);
                        if (!req.Dynamic && req.Width != 0)
                        {
                            fixedSize = requestedSize;
                            ResetWindowFitState();
                            FitWindowToAspect(applied.Width, applied.Height);
                            RememberDisplay();
                        }
                        SetFrameSize(applied.Width, applied.Height);
                    }
                    autoResizeAttempts = 0;
                    UpdateCursor();
                    Render();
                }
                else if (req.UserInitiated)
                {
                    userResizePending = true;
                    ResizeRejected();
                }
                else if (req.Dynamic && ShouldAutoResizeGuest() && externalPendingResize == null && ++autoResizeAttempts < 4)
                {
                    autoResizeTimer.Interval = TimeSpan.FromMilliseconds(800);
                    autoResizeTimer.Start();
                }
            }
        }
        finally { externalResizeInFlight = false; }
    }

    private void RestoreGuestSizeIfNeeded()
    {
        if (SupportsDynamicExternalDisplay)
        {
            if (closing || view != View.Connected || !CanChangeDisplay ||
                ConsoleBackend.GetDesktopControls(connection) is not { HasControl: true } controls) return;
            if (fixedSize is { } preset)
            {
                uint presetScale = EffectiveDesktopScale(preset.Width);
                if (liveSize != preset || appliedGuestScale != presetScale)
                    EnqueueExternalDisplayResize(controls.Connection, preset.Width, preset.Height, presetScale, dynamic: false, userInitiated: false);
            }
            else ScheduleAutoGuestResize(delayMs: 200);
            return;
        }
        if (closing || view != View.Connected || !IsEnhanced || !CanChangeDisplay || DisplayModes != null ||
            connection?.Video?.SupportsResize != true)
            return;
        if (fixedSize is not { } target)
        {
            ScheduleAutoGuestResize();
            return;
        }
        var (guestW, guestH, scale) = GuestTarget(target.Width, target.Height);
        if (liveSize == (guestW, guestH) && appliedGuestScale == scale) return;
        userResizePending = false;
        if (connection.Video.Resize(guestW, guestH, scale))
        {
            bool scaleChanged = appliedGuestScale != scale;
            appliedGuestScale = scale;
            if (scaleChanged) UpdateCursor();
        }
    }

    private void StretchSwapChainForClientSize(int clientWidthPx, int clientHeightPx)
    {
        if (closing || !ShouldAutoResizeGuest() || liveSize is not { } size || gpuRenderer is not { } renderer || Root.XamlRoot == null)
            return;
        double hostScale = HostScaleFactor();
        if (hostScale <= 0) return;
        double titleH = TitleStrip.Visibility == Visibility.Visible ? (TitleStrip.ActualHeight > 0 ? TitleStrip.ActualHeight : 40.0) : 0.0;
        double dipW = clientWidthPx / hostScale;
        double dipH = clientHeightPx / hostScale - titleH;
        if (dipW <= 1 || dipH <= 1) return;
        int targetW = (int)Math.Round(dipW * hostScale);
        int targetH = (int)Math.Round(dipH * hostScale);
        if (Math.Abs(size.Width - targetW) <= 4 && Math.Abs(size.Height - targetH) <= 4) return;
        Surface.Width = dipW;
        Surface.Height = dipH;
        CursorClip.Rect = new(0, 0, dipW, dipH);
        lock (renderMetricsGate)
        {
            renderDipWidth = dipW;
            renderDipHeight = dipH;
            renderViewportDipW = dipW;
            renderViewportDipH = dipH;
            renderRasterScale = hostScale;
        }
        ScheduleDisplaySizeUpdate(renderer, size.Width, size.Height, notifyGpuFailure: true);
    }

    private void ScheduleDisplaySizeUpdate(ConsoleSwapChainRenderer renderer, int sourceWidth, int sourceHeight, bool notifyGpuFailure)
    {
        lock (renderMetricsGate)
        {
            pendingResizeRenderer = renderer;
            pendingResizeSourceW = sourceWidth;
            pendingResizeSourceH = sourceHeight;
            pendingResizeNotifyGpu |= notifyGpuFailure;
            if (displaySizeUpdateQueued) return;
            displaySizeUpdateQueued = true;
        }
        if (renderWorker == null) ApplyPendingDisplaySize();
        else if (!renderWorker.Enqueue(ApplyPendingDisplaySize))
        {
            lock (renderMetricsGate) displaySizeUpdateQueued = false;
        }
    }

    private void ApplyPendingDisplaySize()
    {
        ConsoleSwapChainRenderer? renderer;
        int sourceWidth, sourceHeight;
        double dipWidth, dipHeight;
        bool notifyGpu;
        lock (renderMetricsGate)
        {
            displaySizeUpdateQueued = false;
            renderer = pendingResizeRenderer;
            pendingResizeRenderer = null;
            notifyGpu = pendingResizeNotifyGpu;
            pendingResizeNotifyGpu = false;
            sourceWidth = pendingResizeSourceW;
            sourceHeight = pendingResizeSourceH;
            dipWidth = renderDipWidth;
            dipHeight = renderDipHeight;
        }
        if (renderer != null && renderer.HasSurface(sourceWidth, sourceHeight) &&
            !renderer.UpdateDisplaySize(dipWidth, dipHeight) && notifyGpu && renderPath == ConsoleTransportKind.GpuShared)
            frames?.NotifyGpuTransientFailure();
    }

    private void SizeSurface()
    {
        if (liveSize is not { } size || Viewport.ActualWidth <= 0 || Viewport.ActualHeight <= 0) return;
        bool fit = UsesGuestDesktopScale || zoom == 0;
        var bars = fit ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        Scroll.HorizontalScrollBarVisibility = Scroll.VerticalScrollBarVisibility = bars;
        double hostScale = HostScaleFactor();
        bool stretchingForResize = ShouldAutoResizeGuest() && ViewportNeedsGuestResize(size.Width, size.Height);
        (double width, double height) = stretchingForResize
            ? (Viewport.ActualWidth, Viewport.ActualHeight)
            : ConsoleDisplayPolicy.ComputeSurfaceDipSize(
                size.Width, size.Height, Viewport.ActualWidth, Viewport.ActualHeight,
                hostScale, zoom, fit, preferExactPixelMatch: UsesGuestDesktopScale);
        Surface.Width = width;
        Surface.Height = height;
        CursorClip.Rect = new(0, 0, width, height);
        UpdateCompositionScale();
        lock (renderMetricsGate)
        {
            renderDipWidth = width;
            renderDipHeight = height;
            renderViewportDipW = Viewport.ActualWidth;
            renderViewportDipH = Viewport.ActualHeight;
            renderRasterScale = hostScale;
            renderZoom = zoom;
            renderFit = fit;
            renderPreferExact = UsesGuestDesktopScale;
        }
        if (gpuRenderer is { } renderer)
            ScheduleDisplaySizeUpdate(renderer, size.Width, size.Height, notifyGpuFailure: true);
        UpdateCursor();
        if (relativeMouseActive && TryComputeSurfaceCenterClipRect(out int cl, out int ct, out int cr, out int cb))
            relativeMouseHost?.UpdateClipRect(cl, ct, cr, cb);
    }

    private ConsoleCursor? cursorShape;
    private ConsoleCursorState? cursorState;
    private bool hasNativeShape, receivedShape;
#if DEBUG
    private bool? lastLoggedCursorVisible;
#endif
    private double cursorHostScale, cursorGuestScale;

    private static bool SameCursorShape(ConsoleCursor? a, ConsoleCursor? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        return a.Width == b.Width && a.Height == b.Height && a.HotX == b.HotX && a.HotY == b.HotY &&
            a.Pixels.AsSpan().SequenceEqual(b.Pixels);
    }

    private double CurrentGuestCursorScale() => UsesGuestDesktopScale ? appliedGuestScale / 100.0 : 1.0;

    private void UpdateCursorShape()
    {
        hasNativeShape = false;
        RemoteCursor.Source = null;
        if (cursorShape is { } shape && ValidShape(shape) && cursorState != null)
        {
            double hostRaster = HostScaleFactor();
            var metrics = ConsoleDisplayPolicy.ComputeCursorMetrics(
                shape.Width, shape.Height, shape.HotX, shape.HotY,
                hostRaster, ConsoleSurface.GetHostCursorFactor(hostRaster), CurrentGuestCursorScale());
            var data = ConsoleDisplayPolicy.ScaleBgraCursor(shape.Width, shape.Height, shape.Pixels, metrics.Width, metrics.Height);
            var image = new WriteableBitmap(metrics.Width, metrics.Height);
            using var pixels = image.PixelBuffer.AsStream();
            // WriteableBitmap uses premultiplied BGRA.
            for (int i = 0; i < data.Length; i += 4)
                for (int c = 0; c < 3; c++) data[i + c] = (byte)((data[i + c] * data[i + 3] + 127) / 255);
            pixels.Write(data);
            image.Invalidate();
            RemoteCursor.Source = image;
        }
        UpdateCursor();
#if DEBUG
        bool cursorVisible = cursorShape != null;
        if (lastLoggedCursorVisible != cursorVisible)
        {
            lastLoggedCursorVisible = cursorVisible;
            AppDiagnostics.Write("RelativeMouse", "CursorShape",
                $"shape={(cursorShape is { } cs ? $"{cs.Width}x{cs.Height}" : "null")} rel={relativeMouseActive} active={active} kbd={keyboardCaptured} sup={relativeAutoSuppressed}");
        }
#endif
        SyncAutoRelativeMouse(fromCursorChange: true);
    }

    private static bool ValidShape(ConsoleCursor s) => s.Width is > 0 and <= 384 && s.Height is > 0 and <= 384 &&
        s.HotX >= 0 && s.HotX < s.Width && s.HotY >= 0 && s.HotY < s.Height && s.Pixels.Length == s.Width * s.Height * 4;

    private void UpdateCursor()
    {
        RemoteCursor.Visibility = Visibility.Collapsed;
        if (view != View.Connected || (!relativeMouseActive && !pointerOverSurface && capturedPointer == null))
        {
            Surface.ResetCursor();
            hasNativeShape = false;
            return;
        }
        if (relativeMouseActive) { Surface.SetBlankCursor(true); hasNativeShape = false; return; }
        bool interactive = Input != null;
        double hostRaster = HostScaleFactor();
        double guestScale = CurrentGuestCursorScale();
        if (cursorState is { } state)
        {
            Surface.SetBlankCursor(interactive && (state.Composited || !state.Visible || (cursorShape is { } s && ValidShape(s))));
            hasNativeShape = false;
            if (state.Composited || !state.Visible || state.CoordinateSpace != ConsoleCoordinateSpace.DesktopPixels ||
                liveSize is not { } size || cursorShape is not { } shape || !ValidShape(shape)) return;
            if (RemoteCursor.Source == null) { UpdateCursorShape(); return; }
            var metrics = ConsoleDisplayPolicy.ComputeCursorMetrics(
                shape.Width, shape.Height, shape.HotX, shape.HotY,
                hostRaster, ConsoleSurface.GetHostCursorFactor(hostRaster), guestScale);
            double sx = Surface.Width / size.Width, sy = Surface.Height / size.Height;
            RemoteCursor.Width = metrics.DipWidth;
            RemoteCursor.Height = metrics.DipHeight;
            Canvas.SetLeft(RemoteCursor, state.X * sx - metrics.DipHotX);
            Canvas.SetTop(RemoteCursor, state.Y * sy - metrics.DipHotY);
            RemoteCursor.Visibility = Visibility.Visible;
        }
        else if (interactive && cursorShape is { } legacy && ValidShape(legacy))
        {
            if (!hasNativeShape || Math.Abs(cursorHostScale - hostRaster) > 0.01 || Math.Abs(cursorGuestScale - guestScale) > 0.01)
            {
                Surface.SetRemoteCursor(legacy.Width, legacy.Height, legacy.HotX, legacy.HotY, legacy.Pixels, hostRaster, guestScale);
                cursorHostScale = hostRaster;
                cursorGuestScale = guestScale;
                hasNativeShape = true;
            }
        }
        else { Surface.SetBlankCursor(interactive && receivedShape); hasNativeShape = false; }
    }

    private async Task<ConsoleFrame?> CaptureFrameAsync(IConsoleConnection? source)
    {
        if (!CanDisplay) return null;
        if (sessionState.Transport != ConsoleTransportKind.GpuShared) return source?.Video?.CaptureFrame();
        var worker = renderWorker;
        var renderer = gpuRenderer;
        if (worker == null || renderer == null) return null;
        var readback = await worker.InvokeAsync(() => renderer.BeginReadback());
        if (readback == null) return null;
        try
        {
            for (int i = 0; i < 100 && source == connection && CanDisplay; i++)
            {
                if (await worker.InvokeAsync(() => readback.Read()) is { } frame) return frame;
                await Task.Delay(10);
            }
            return null;
        }
        finally
        {
            readback.Dispose();
        }
    }

    private async void OnScreenshot(object sender, RoutedEventArgs e) => await UiEvent.RunAsync(async () =>
    {
        var source = connection;
        int width, height;
        byte[] pixels;
        using (var frame = await CaptureFrameAsync(source))
        {
            if (frame == null) { Notify(L10n.Get("Console_NoFrame"), InfoBarSeverity.Informational); return; }
            width = frame.Width;
            height = frame.Height;
            if (frame.Stride == width * 4) pixels = frame.CopyPixels();
            else
            {
                pixels = new byte[width * height * 4];
                for (int y = 0; y < height; y++) frame.Pixels.Slice(y * frame.Stride, width * 4).CopyTo(pixels.AsSpan(y * width * 4));
            }
        }
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)width, (uint)height, 96, 96, pixels);
        await encoder.FlushAsync();
        if (!CanDisplay || source != connection) return;
        stream.Seek(0);
        var data = new DataPackage();
        data.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
        Clipboard.SetContent(data);
        Clipboard.Flush();
        Notify(L10n.Get("Console_Copied"), InfoBarSeverity.Success);
    }, Notify);
}
