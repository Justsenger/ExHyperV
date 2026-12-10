using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using ExHyperV.App.Diagnostics;
using ExHyperV.App.Localization;
using WinRT;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.App.UI.Shared.ConsoleHost;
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
        connection is ConsoleIpcSession { CanTakeControl: true };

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
    private sealed class PendingTakeoverWheel(ushort x, ushort y, int delta) : PendingTakeoverInput
    {
        internal ushort X => x;
        internal ushort Y => y;
        internal int Delta => delta;
    }

    private readonly List<PendingTakeoverInput> pendingTakeoverInputs = [];
    private Task<bool>? activeTakeoverTask;

    private Task<bool> TryAcquireInputControlAsync() => activeTakeoverTask ??= RunTakeoverAsync();

    private async Task<bool> RunTakeoverAsync()
    {
        try
        {
            if (connection is not ConsoleIpcSession ipc || !ipc.CanTakeControl)
            {
                pendingTakeoverInputs.Clear();
                return false;
            }
            bool acquired = await ipc.TakeControlAsync();
            if (closing || !active || view != View.Connected || connection != ipc)
            {
                pendingTakeoverInputs.Clear();
                return false;
            }
            sessionState.UpdateGrant(Catalog.Inspect(connectedVmId));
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
                                if (!liveInput.SendPointer(w.X, w.Y, wheel: step)) break;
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
            if (sessionState.ActiveBackend == ConsoleExtensionCatalog.External)
                DispatcherQueue.TryEnqueue(() => { if (!closing) SetPath(ConsoleTransportKind.CpuShared); });
        }
        gpuRenderer ??= CreateRenderer();
        if (!gpuRenderer.IsDisabled && gpuRenderer.TryPresent(frame, damage, dipWidth, dipHeight))
        {
            if (!gpuRenderer.IsPresentPending) RecordPresentedFrame();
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
        if (!gpuRenderer.IsPresentPending) RecordPresentedFrame();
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
        if (SupportsDynamicExternalDisplay)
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
        if (switchFreezeActive)
        {
            long fadeToken = switchFreezeToken;
            if (!DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (!closing && fadeToken == switchFreezeToken)
                    FadeOutSwitchFreeze();
            }))
                FadeOutSwitchFreeze();
        }
        else
        {
            ClearSwitchFreeze();
        }
        if (connectRequestedAt != 0)
        {
            var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(connectRequestedAt);
            AppDiagnostics.Write("Console", "FirstFrameDisplayed", $"vmId={vm.Id:D} elapsedMs={elapsed.TotalMilliseconds:F0} path={renderPath}");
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
        RecordPresentedFrame();
    }

    private void ClearFrame()
    {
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

    private bool SupportsDynamicExternalDisplay => sessionState.ActiveBackend == ConsoleExtensionCatalog.External &&
        connection is ConsoleIpcSession { CanDynamicDisplay: true };

    private bool UsesGuestDesktopScale => IsEnhanced || SupportsDynamicExternalDisplay;

    private bool CanAutoResizeExternal => !closing && view == View.Connected && SupportsDynamicExternalDisplay &&
        CanChangeDisplay && connection is ConsoleIpcSession { HasControl: true } && fixedSize == null;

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

    private bool ViewportNeedsGuestResize(int frameW, int frameH) =>
        TryGetTargetGuestPixelSize(out int targetW, out int targetH) &&
        (Math.Abs(frameW - targetW) > 4 || Math.Abs(frameH - targetH) > 4 ||
         appliedGuestScale != EffectiveDesktopScale(targetW));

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
        if (!ShouldAutoResizeGuest() || !TryGetViewportPixelSize(out int targetW, out int targetH)) return;
        uint targetScale = EffectiveDesktopScale(targetW);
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
            targetW = latestW;
            targetH = latestH;
            targetScale = EffectiveDesktopScale(targetW);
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
            appliedGuestScale = targetScale;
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
        catch (Exception) { }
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
        catch (Exception)
        {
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
                if (closing || req.Source != connection || req.Source is not ConsoleIpcSession { CanDynamicDisplay: true, HasControl: true } ipc ||
                    (!req.UserInitiated && req.Dynamic && fixedSize != null)) continue;
                bool dynamic = req.Width == 0 ? fixedSize == null : req.Dynamic;
                bool wasFullscreen = fullscreen;
                ConsoleDisplayModeResult result;
                try { result = await Task.Run(() => ipc.ResizeDisplay(req.Width, req.Height, req.Scale, dynamic)); }
                catch (Exception) { result = new(false, null); }

                string activeMode = result.ActiveMode is { } mode ? $"{mode.Width}x{mode.Height}" : "none";
                AppDiagnostics.Write("Resize", "ExternalResize", $"target={req.Width}x{req.Height} scale={req.Scale} dynamic={dynamic} fullscreen={wasFullscreen} accepted={result.Accepted} active={activeMode}");
                if (closing || generation != externalResizeGeneration || req.Source != connection || !ipc.HasControl) continue;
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
            if (closing || view != View.Connected || !CanChangeDisplay || connection is not ConsoleIpcSession { HasControl: true } ipc) return;
            if (fixedSize is { } preset)
            {
                uint presetScale = EffectiveDesktopScale(preset.Width);
                if (liveSize != preset || appliedGuestScale != presetScale)
                    EnqueueExternalDisplayResize(ipc, preset.Width, preset.Height, presetScale, dynamic: false, userInitiated: false);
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
        uint scale = EffectiveDesktopScale(target.Width);
        if (liveSize == target && appliedGuestScale == scale) return;
        userResizePending = false;
        if (connection.Video.Resize(target.Width, target.Height, scale))
            appliedGuestScale = scale;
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
            if (frame == null) { Notify(L10n.Get("Console_NoFrame")); return; }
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
        Notify(L10n.Get("Console_Copied"));
    }, Notify);

    private async void OnSas(object sender, RoutedEventArgs e) => await UiEvent.RunAsync(async () =>
    {
        if (Input == null && CanRequestTakeover)
        {
            if (!await TryAcquireInputControlAsync())
            {
                Notify(L10n.Get("Console_InputRejected"));
                return;
            }
        }
        if (Input?.SendKeys((ConsoleKeyEvent[])[new(0x1D, false, true), new(0x38, false, true), new(0x53, true, true),
            new(0x53, true, false), new(0x38, false, false), new(0x1D, false, false)]) != true)
            Notify(L10n.Get("Console_InputRejected"));
        else FocusGuestSurface();
    }, Notify);

    private void OnSurfaceFocus(object sender, RoutedEventArgs e)
    {
        keyboardCaptured = Input != null && confirmation == null;
        if (keyboardCaptured) SyncLocks();
        SyncKeyboardHook();
    }

    private void OnSurfaceBlur(object sender, RoutedEventArgs e) => ReleaseInput();

    private bool FocusGuestSurface()
    {
        if (closing || !active || view != View.Connected || (Input == null && !CanRequestTakeover) || confirmation != null || !Surface.IsTabStop)
            return false;
        bool focused = Surface.FocusState != FocusState.Unfocused || Surface.Focus(FocusState.Programmatic);
        if (focused && Input != null)
        {
            keyboardCaptured = true;
            SyncLocks();
        }
        SyncKeyboardHook();
        return focused;
    }

    private void SyncKeyboardHook()
    {
        if (closing || view != View.Connected || !active || !keyboardCaptured || Input == null || confirmation != null ||
            Surface.FocusState == FocusState.Unfocused)
        {
            keyboardHook?.SetEnabled(false);
            return;
        }
        keyboardHook ??= new(
            WinRT.Interop.WindowNative.GetWindowHandle(this),
            (scanCode, extended, down) => { FlushPendingPointerMoves(); return Input?.SendKey(scanCode, extended, down) ?? false; },
            () => { FlushPendingPointerMoves(); return Input?.SendPause() ?? false; },
            () => DispatcherQueue.TryEnqueue(ReleaseInputAndFocusToolbar));
        keyboardHook.SetEnabled(true);
    }

    private void ReleaseInputAndFocusToolbar()
    {
        if (closing) return;
        relativeAutoSuppressed = true;
        ReleaseInput();
        if (fullscreen) { Capsule.Visibility = Visibility.Visible; Pin.Focus(FocusState.Programmatic); }
        else Switcher.Focus(FocusState.Programmatic);
    }

    private void SyncLocks()
    {
        var flags = ConsoleKeyboardToggleState.None;
        void Add(VirtualKey key, ConsoleKeyboardToggleState flag)
        {
            if ((InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Locked) != 0) flags |= flag;
        }
        Add(VirtualKey.CapitalLock, ConsoleKeyboardToggleState.CapsLock);
        Add(VirtualKey.NumberKeyLock, ConsoleKeyboardToggleState.NumLock);
        Add(VirtualKey.Scroll, ConsoleKeyboardToggleState.ScrollLock);
        Add(VirtualKey.Kana, ConsoleKeyboardToggleState.KanaLock);
        Input?.SynchronizeKeyboard(flags);
    }

    private void StopInput()
    {
        bool currentOwner = Granted(ConsoleCapabilities.Input);
        if (sessionState.StopInputs() && currentOwner) connection?.Input?.ReleaseAllInputs();
        ForgetInput();
    }

    private void ReleaseInput()
    {
        if ((keyboardCaptured || capturedPointer != null) && sessionState.CanInput && Granted(ConsoleCapabilities.Input))
            connection?.Input?.ReleaseAllInputs();
        ForgetInput();
    }

    private void ForgetInput()
    {
        ResetPointerPacers();
        touchHoldTimer.Stop();
        touchTracker.Reset();
        pendingTakeoverInputs.Clear();
        SetRelativeMouseActive(false);
        keyboardCaptured = false;
        capturedPointer = null;
        pressedButtons = ConsolePointerButton.None;
        keyboardHook?.SetEnabled(false);
        Surface.ReleasePointerCaptures();
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape || keyboardCaptured || !fullscreen) return;
        SetFullscreen(false);
        e.Handled = true;
    }

    private void OnGuestKeyDown(object sender, KeyRoutedEventArgs e) => GuestKey(e, true);
    private void OnGuestKeyUp(object sender, KeyRoutedEventArgs e) => GuestKey(e, false);

    private void GuestKey(KeyRoutedEventArgs e, bool down)
    {
        if ((uint)e.OriginalKey is >= 0xA6 and <= 0xB7) return;
        var status = e.KeyStatus;
        ushort scanCode = (ushort)status.ScanCode;
        bool extended = status.IsExtendedKey;
        bool isPause = e.OriginalKey == VirtualKey.Pause;
        if (!keyboardCaptured || Input is not { } input)
        {
            if (CanRequestTakeover)
            {
                if (down)
                {
                    if (pendingTakeoverInputs.Count < 16)
                        pendingTakeoverInputs.Add(new PendingTakeoverKey(scanCode, extended, isPause));
                    _ = TryAcquireInputControlAsync();
                    e.Handled = true;
                }
                else if (activeTakeoverTask != null)
                {
                    for (int i = pendingTakeoverInputs.Count - 1; i >= 0; i--)
                    {
                        if (pendingTakeoverInputs[i] is PendingTakeoverKey k &&
                            k.ScanCode == scanCode && k.Extended == extended && k.StillDown)
                        {
                            k.StillDown = false;
                            break;
                        }
                    }
                    e.Handled = true;
                }
            }
            return;
        }
        FlushPendingPointerMoves(input);
        bool accepted = isPause ? !down || input.SendPause()
            : input.SendKey(scanCode, extended, down);
        if (!accepted && !down) Input?.ReleaseAllInputs();
        e.Handled = true;
    }

    private bool PointOnScreen(PointerRoutedEventArgs e, out ushort x, out ushort y, bool allowStandby = false)
        => TryGetGuestPoint(e, out _, out x, out y, allowOutside: false, allowStandby: allowStandby);

    private bool TryGetGuestPoint(PointerRoutedEventArgs e, out Windows.Foundation.Point dip, out ushort x, out ushort y, bool allowOutside, bool allowStandby = false)
    {
        dip = default;
        x = y = 0;
        if (liveSize is not { } size || (Input == null && (!allowStandby || !CanRequestTakeover)) || Surface.ActualWidth <= 0 || Surface.ActualHeight <= 0) return false;
        dip = e.GetCurrentPoint(Surface).Position;
        return TryMapGuestPoint(size.Width, size.Height, dip, e.Pointer.PointerId, out x, out y, allowOutside);
    }

    private bool TryMapGuestPoint(int width, int height, Windows.Foundation.Point dip, uint pointerId, out ushort x, out ushort y, bool allowOutside)
    {
        x = y = 0;
        if (!allowOutside && capturedPointer != pointerId &&
            (dip.X < 0 || dip.Y < 0 || dip.X >= Surface.ActualWidth || dip.Y >= Surface.ActualHeight)) return false;
        x = (ushort)Math.Clamp(dip.X * width / Surface.ActualWidth, 0, width - 1);
        y = (ushort)Math.Clamp(dip.Y * height / Surface.ActualHeight, 0, height - 1);
        return true;
    }

    private (ushort X, ushort Y) ClampToLiveScreen(ushort x, ushort y)
    {
        if (liveSize is not { } size || size.Width <= 0 || size.Height <= 0) return (x, y);
        return ((ushort)Math.Min(x, size.Width - 1), (ushort)Math.Min(y, size.Height - 1));
    }

    private void HandlePointerLeftSurface()
    {
        if (closing) return;
        if (!pointerOverSurface) return;
        FlushPendingAbsolutePointerMove();
        pointerOverSurface = false;
        hiddenCursorMouseMoves = 0;
        lastMouseClickTick = 0;
        if (capturedPointer == null && !relativeMouseActive) UpdateCursor();
    }

    private void HandleTopBarPointerPressed()
    {
        if (closing) return;
        keyboardHook?.SetEnabled(false);
        ReleaseInput();
        pointerOverSurface = false;
        hiddenCursorMouseMoves = 0;
        lastMouseClickTick = 0;
        UpdateCursor();
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Touch) HandlePointerLeftSurface();
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (relativeMouseActive) return;
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch &&
            (touchTracker.IsOtherTouchBlocked(e.Pointer.PointerId) || touchTracker.ShouldConsumePointer(e.Pointer.PointerId)))
            return;
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Touch)
        {
            pointerOverSurface = true;
            UpdateCursor();
        }
        if (PointOnScreen(e, out var x, out var y) && Input is { } input)
            SendImmediateAbsolutePointerMove(input, x, y);
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch)
        {
            HandleTouchMoved(e);
            return;
        }
        if (!pointerOverSurface && PointOnScreen(e, out _, out _) && IsCursorPhysicallyInsideSurface())
        {
            pointerOverSurface = true;
            UpdateCursor();
        }
        // WinUI reports additional button transitions during a chord as movements.
        var point = e.GetCurrentPoint(Surface);
        var kind = point.Properties.PointerUpdateKind;
        if (PointerButton(kind) != ConsolePointerButton.None)
        {
            PointerButtonChanged(e, kind is PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.MiddleButtonPressed or PointerUpdateKind.RightButtonPressed);
            return;
        }
        if (relativeMouseActive)
        {
            e.Handled = true;
            return;
        }
        var input = Input;
        if (input == null || liveSize is not { } size || Surface.ActualWidth <= 0 || Surface.ActualHeight <= 0)
            return;
        if (!TryMapGuestPoint(size.Width, size.Height, point.Position, e.Pointer.PointerId, out var x, out var y, allowOutside: false))
            return;
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && receivedShape && cursorShape == null &&
            keyboardCaptured && !relativeAutoSuppressed && input.SupportsRelativePointer)
        {
            if (++hiddenCursorMouseMoves >= 2)
            {
                SyncAutoRelativeMouse(fromCursorChange: false);
                if (relativeMouseActive) { e.Handled = true; return; }
            }
        }
        SendPacedAbsolutePointerMove(input, x, y);
    }

    private static ConsolePointerButton PointerButton(PointerUpdateKind kind) => kind switch
    {
        PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.LeftButtonReleased => ConsolePointerButton.Left,
        PointerUpdateKind.RightButtonPressed or PointerUpdateKind.RightButtonReleased => ConsolePointerButton.Right,
        PointerUpdateKind.MiddleButtonPressed or PointerUpdateKind.MiddleButtonReleased => ConsolePointerButton.Middle,
        _ => ConsolePointerButton.None
    };

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch)
        {
            HandleTouchPressed(e);
            return;
        }
        if (touchTracker.IsActive)
        {
            touchHoldTimer.Stop();
            touchTracker.Reset();
        }
        PointerButtonChanged(e, true);
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch)
        {
            HandleTouchEnded(e, canceled: false);
            return;
        }
        PointerButtonChanged(e, false);
    }

    private void HandleTouchPressed(PointerRoutedEventArgs e)
    {
        if (touchTracker.IsActive) { e.Handled = true; return; }
        if (!TryGetGuestPoint(e, out var dip, out ushort x, out ushort y, allowOutside: false, allowStandby: true)) return;
        if (Input is not { } input)
        {
            if (!CanRequestTakeover) return;
            if (!touchTracker.Begin(e.Pointer.PointerId, dip.X, dip.Y, x, y)) { e.Handled = true; return; }
            Surface.Focus(FocusState.Programmatic);
            if (Surface.CapturePointer(e.Pointer)) capturedPointer = e.Pointer.PointerId;
            touchHoldTimer.Stop();
            touchHoldTimer.Start();
            _ = TryAcquireInputControlAsync();
            e.Handled = true;
            return;
        }
        if (!touchTracker.Begin(e.Pointer.PointerId, dip.X, dip.Y, x, y)) { e.Handled = true; return; }

        Surface.Focus(FocusState.Programmatic);
        if (!keyboardCaptured) { keyboardCaptured = true; SyncLocks(); }
        SyncKeyboardHook();
        if (Surface.CapturePointer(e.Pointer)) capturedPointer = e.Pointer.PointerId;
        SendImmediateAbsolutePointerMove(input, x, y);
        touchHoldTimer.Stop();
        touchHoldTimer.Start();
        e.Handled = true;
    }

    private void HandleTouchMoved(PointerRoutedEventArgs e)
    {
        uint id = e.Pointer.PointerId;
        if (!touchTracker.ShouldConsumePointer(id))
        {
            if (touchTracker.IsActive) e.Handled = true;
            return;
        }
        if (Input is not { } input || !TryGetGuestPoint(e, out var dip, out ushort x, out ushort y, allowOutside: true))
        {
            touchHoldTimer.Stop();
            touchTracker.Reset();
            return;
        }

        switch (touchTracker.Move(id, dip.X, dip.Y, x, y))
        {
            case ConsoleTouchMoveAction.StartLeftDrag:
                touchHoldTimer.Stop();
                var (sx, sy) = ClampToLiveScreen(touchTracker.StartX, touchTracker.StartY);
                SendImmediateAbsolutePointerMove(input, sx, sy);
                pressedButtons |= ConsolePointerButton.Left;
                if (input.SendPointer(sx, sy, ConsolePointerButton.Left, true))
                {
                    SendPacedAbsolutePointerMove(input, x, y);
                }
                else
                {
                    pressedButtons &= ~ConsolePointerButton.Left;
                    input.ReleaseAllInputs();
                }
                break;
            case ConsoleTouchMoveAction.ContinueLeftDrag:
                SendPacedAbsolutePointerMove(input, x, y);
                break;
        }
        e.Handled = true;
    }

    private void HandleTouchEnded(PointerRoutedEventArgs e, bool canceled)
    {
        uint id = e.Pointer.PointerId;
        if (!touchTracker.ShouldConsumePointer(id))
        {
            if (touchTracker.IsActive) e.Handled = true;
            return;
        }

        touchHoldTimer.Stop();
        ushort? gx = null, gy = null;
        if (!canceled && TryGetGuestPoint(e, out _, out ushort mx, out ushort my, allowOutside: true))
        {
            gx = mx;
            gy = my;
        }

        var result = touchTracker.End(id, gx, gy, canceled);
        if (Input is { } input)
        {
            switch (result.Kind)
            {
                case ConsoleTouchEndKind.EmitLeftClick:
                    var (cx, cy) = ClampToLiveScreen(result.X, result.Y);
                    EmitTouchClick(input, cx, cy, ConsolePointerButton.Left);
                    break;
                case ConsoleTouchEndKind.ReleaseLeftDrag:
                    var (rx, ry) = ClampToLiveScreen(result.X, result.Y);
                    FlushAbsolutePointerBeforeDiscreteEvent(input, rx, ry);
                    pressedButtons &= ~ConsolePointerButton.Left;
                    if (!input.SendPointer(rx, ry, ConsolePointerButton.Left, false))
                    {
                        pressedButtons = ConsolePointerButton.None;
                        input.ReleaseAllInputs();
                    }
                    break;
            }
        }

        if (capturedPointer == id)
        {
            capturedPointer = null;
            Surface.ReleasePointerCapture(e.Pointer);
        }
        e.Handled = true;
    }

    private void OnTouchHoldTick(object? sender, object e)
    {
        touchHoldTimer.Stop();
        if (closing || Input is not { } input)
        {
            touchTracker.Reset();
            return;
        }
        if (touchTracker.TryTriggerHold(out ushort x, out ushort y))
        {
            var (rx, ry) = ClampToLiveScreen(x, y);
            EmitTouchClick(input, rx, ry, ConsolePointerButton.Right);
        }
    }

    private void EmitTouchClick(IConsoleInput input, ushort x, ushort y, ConsolePointerButton button)
    {
        SendImmediateAbsolutePointerMove(input, x, y);
        if (!input.SendPointer(x, y, button, true))
            return;
        if (!input.SendPointer(x, y, button, false))
        {
            pressedButtons = ConsolePointerButton.None;
            input.ReleaseAllInputs();
        }
    }

    private void PointerButtonChanged(PointerRoutedEventArgs e, bool down)
    {
        if (!PointOnScreen(e, out var x, out var y, allowStandby: true)) return;
        var properties = e.GetCurrentPoint(Surface).Properties;
        var button = PointerButton(properties.PointerUpdateKind);
        if (button == ConsolePointerButton.None) return;
        if (Input is not { } input)
        {
            if (!CanRequestTakeover) return;
            if (((pressedButtons & button) != 0) == down) { e.Handled = true; return; }
            if (down)
            {
                pressedButtons |= button;
                if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse)
                {
                    relativeAutoSuppressed = false;
                    lastMouseClickTick = Environment.TickCount64;
                }
                Surface.Focus(FocusState.Programmatic);
                if (Surface.CapturePointer(e.Pointer)) capturedPointer = e.Pointer.PointerId;
                if (pendingTakeoverInputs.Count < 16)
                    pendingTakeoverInputs.Add(new PendingTakeoverButton(x, y, button));
                _ = TryAcquireInputControlAsync();
            }
            else
            {
                pressedButtons &= ~button;
                if (activeTakeoverTask != null)
                {
                    for (int i = pendingTakeoverInputs.Count - 1; i >= 0; i--)
                    {
                        if (pendingTakeoverInputs[i] is PendingTakeoverButton b && b.Button == button && b.StillDown)
                        {
                            b.StillDown = false;
                            b.UpX = x;
                            b.UpY = y;
                            break;
                        }
                    }
                }
                if (!properties.IsLeftButtonPressed && !properties.IsRightButtonPressed && !properties.IsMiddleButtonPressed && capturedPointer != null)
                {
                    capturedPointer = null;
                    Surface.ReleasePointerCapture(e.Pointer);
                    RefreshPointerAfterCapture();
                }
            }
            e.Handled = true;
            return;
        }
        // Deduplicate WinUI's repeated PointerUpdateKind transitions across PointerPressed and PointerMoved.
        if (((pressedButtons & button) != 0) == down) { e.Handled = true; return; }
        if (down) pressedButtons |= button;
        else pressedButtons &= ~button;
        if (down)
        {
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse)
            {
                relativeAutoSuppressed = false;
                lastMouseClickTick = Environment.TickCount64;
            }
            if (!relativeMouseActive)
            {
                Surface.Focus(FocusState.Programmatic);
                if (!keyboardCaptured) { keyboardCaptured = true; SyncLocks(); }
                SyncKeyboardHook();
                if (Surface.CapturePointer(e.Pointer)) capturedPointer = e.Pointer.PointerId;
            }
        }
        bool sent;
        if (relativeMouseActive && input.SupportsRelativePointer)
        {
            FlushPendingRelativePointerMove(input);
            sent = input.SendRelativePointer(0, 0, button, down);
        }
        else
        {
            FlushAbsolutePointerBeforeDiscreteEvent(input, x, y);
            sent = input.SendPointer(x, y, button, down);
        }
        if (!sent && !down)
        {
            pressedButtons = ConsolePointerButton.None;
            Input?.ReleaseAllInputs();
        }
        if (!down && !properties.IsLeftButtonPressed && !properties.IsRightButtonPressed && !properties.IsMiddleButtonPressed)
        {
            if (capturedPointer != null)
            {
                capturedPointer = null;
                Surface.ReleasePointerCapture(e.Pointer);
                RefreshPointerAfterCapture();
            }
        }
        e.Handled = true;
    }

    private void OnPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch)
            HandleTouchEnded(e, canceled: true);
        OnCaptureLost(sender, e);
    }

    private void OnCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch)
            HandleTouchEnded(e, canceled: true);
        if (capturedPointer == e.Pointer.PointerId)
        {
            capturedPointer = null;
            pressedButtons = ConsolePointerButton.None;
            Input?.ReleaseAllInputs();
        }
        RefreshPointerAfterCapture();
    }

    private void RefreshPointerAfterCapture()
    {
        pointerOverSurface = active && IsCursorPhysicallyInsideSurface();
        if (!pointerOverSurface) UpdateCursor();
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        var properties = e.GetCurrentPoint(Surface).Properties;
        if (properties.IsHorizontalMouseWheel || !PointOnScreen(e, out var x, out var y, allowStandby: true)) return;
        int delta = properties.MouseWheelDelta;
        if (delta == 0) return;
        if (Input == null)
        {
            if (!CanRequestTakeover) return;
            if (pendingTakeoverInputs.Count < 16)
                pendingTakeoverInputs.Add(new PendingTakeoverWheel(x, y, delta));
            _ = TryAcquireInputControlAsync();
            e.Handled = true;
            return;
        }
        if (relativeMouseActive && Input is { SupportsRelativePointer: true } relBeforeWheel)
            FlushPendingRelativePointerMove(relBeforeWheel);
        else if (Input is { } absBeforeWheel)
            FlushAbsolutePointerBeforeDiscreteEvent(absBeforeWheel, x, y);
        while (delta != 0)
        {
            short step = (short)Math.Clamp(delta, -120, 120);
            bool sent = relativeMouseActive && Input is { SupportsRelativePointer: true } rel
                ? rel.SendRelativePointer(0, 0, wheel: step)
                : Input?.SendPointer(x, y, wheel: step) == true;
            if (!sent) break;
            delta -= step;
        }
        e.Handled = true;
    }

    private bool IsCursorPhysicallyInsideSurface()
    {
        if (Root.XamlRoot == null || Surface.ActualWidth <= 0 || Surface.ActualHeight <= 0) return false;
        nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (!ConsoleRelativeMouseHost.TryGetCursorScreenPos(out int sx, out int sy) ||
            !ConsoleRelativeMouseHost.TryScreenToClient(hwnd, sx, sy, out int cx, out int cy)) return false;
        double scale = HostScaleFactor();
        var point = new Windows.Foundation.Point(cx / scale, cy / scale);
        bool Contains(FrameworkElement element)
        {
            var origin = element.TransformToVisual(Root).TransformPoint(default);
            return point.X >= origin.X && point.X < origin.X + element.ActualWidth &&
                point.Y >= origin.Y && point.Y < origin.Y + element.ActualHeight;
        }
        return Contains(Surface) && Contains(Viewport) && !(Capsule.Visibility == Visibility.Visible && Contains(Capsule)) &&
            !Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).Any(popup => popup.IsOpen);
    }

    private bool TryComputeSurfaceCenterClipRect(out int left, out int top, out int right, out int bottom)
    {
        left = top = right = bottom = 0;
        if (Root.XamlRoot is null || Surface.ActualWidth <= 0 || Surface.ActualHeight <= 0) return false;
        var centerDip = Surface.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(Surface.ActualWidth / 2.0, Surface.ActualHeight / 2.0));
        double scale = HostScaleFactor();
        int clientX = (int)Math.Round(centerDip.X * scale);
        int clientY = (int)Math.Round(centerDip.Y * scale);
        nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (!ConsoleRelativeMouseHost.TryClientToScreen(hwnd, clientX, clientY, out int sx, out int sy)) return false;
        left = sx;
        top = sy;
        right = sx + 1;
        bottom = sy + 1;
        return true;
    }

    private void EnsureCursorHost()
    {
        relativeMouseHost ??= new(WinRT.Interop.WindowNative.GetWindowHandle(this), OnRawMouseDelta,
            () => SetRelativeMouseActive(false), HandleTopBarPointerPressed,
            () => pointerOverSurface && IsCursorPhysicallyInsideSurface(), () => Surface.BlankCursorHandle, HandlePointerLeftSurface);
    }

    private void SetRelativeMouseActive(bool enable)
    {
        relativeExitTimer.Stop();
        if (enable)
        {
            if (relativeMouseActive || closing || !active || !pointerOverSurface || !IsCursorPhysicallyInsideSurface() || !keyboardCaptured || Input is not { SupportsRelativePointer: true }) return;
            if (!TryComputeSurfaceCenterClipRect(out int l, out int t, out int r, out int b)) return;
            EnsureCursorHost();
            if (relativeMouseHost?.SetActive(true, l, t, r, b) == true)
            {
                FlushPendingAbsolutePointerMove();
                relativeMoveFlushTimer?.Stop();
                relativePointerPacer.Reset();
                relativeMouseActive = true;
                hiddenCursorMouseMoves = 0;
                Surface.SetBlankCursor(true);
#if DEBUG
                AppDiagnostics.Write("RelativeMouse", "Enabled", $"clip=({l},{t},{r},{b})");
#endif
            }
            return;
        }

        bool wasActive = relativeMouseActive;
        if (wasActive) FlushPendingRelativePointerMove();
        relativeMoveFlushTimer?.Stop();
        relativePointerPacer.Reset();
        relativeMouseActive = false;
        hiddenCursorMouseMoves = 0;
        relativeMouseHost?.SetActive(false);
#if DEBUG
        if (wasActive) AppDiagnostics.Write("RelativeMouse", "Disabled", $"cursor={(cursorShape != null)} active={active} kbd={keyboardCaptured}");
#endif
        if (wasActive && !closing) UpdateCursor();
    }

    private void SuppressAutoRelativeMouse(int durationMs)
    {
        long until = Environment.TickCount64 + durationMs;
        if (until > suppressAutoRelativeUntilTick) suppressAutoRelativeUntilTick = until;
        hiddenCursorMouseMoves = 0;
        if (relativeMouseActive) SetRelativeMouseActive(false);
    }

    private void SyncAutoRelativeMouse(bool fromCursorChange)
    {
        if (cursorShape != null)
        {
            hiddenCursorMouseMoves = 0;
            relativeAutoSuppressed = false;
            if (relativeMouseActive)
            {
                if (!relativeExitTimer.IsEnabled) relativeExitTimer.Start();
            }
            return;
        }

        relativeExitTimer.Stop();

        if (!receivedShape || !active || !pointerOverSurface || !IsCursorPhysicallyInsideSurface() || !keyboardCaptured || relativeAutoSuppressed ||
            (IsEnhanced && !guestLoggedIn) || Environment.TickCount64 < suppressAutoRelativeUntilTick ||
            Input is not { SupportsRelativePointer: true })
        {
            hiddenCursorMouseMoves = 0;
            if (relativeMouseActive) SetRelativeMouseActive(false);
            return;
        }

        if (!relativeMouseActive)
        {
            bool recentClick = fromCursorChange && lastMouseClickTick != 0 && (Environment.TickCount64 - lastMouseClickTick) < 1500;
            if (recentClick || hiddenCursorMouseMoves >= 2)
                SetRelativeMouseActive(true);
        }
    }

    private void OnRelativeExitTick(object? sender, object e)
    {
        relativeExitTimer.Stop();
        if (closing || !relativeMouseActive) return;
        if (cursorShape != null) SetRelativeMouseActive(false);
    }

    private void OnRawMouseDelta(int dx, int dy)
    {
        if (!relativeMouseActive || closing || Input is not { SupportsRelativePointer: true } input) return;
        SendPacedRelativePointerMove(input, dx, dy);
    }

    private void SendImmediateAbsolutePointerMove(IConsoleInput input, ushort x, ushort y)
    {
        pointerMoveFlushTimer?.Stop();
        input.SendPointer(x, y);
        pointerMovePacer.NoteSent(x, y, System.Diagnostics.Stopwatch.GetTimestamp());
    }

    private void SendPacedAbsolutePointerMove(IConsoleInput input, ushort x, ushort y)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        switch (pointerMovePacer.Submit(x, y, now, out ushort sendX, out ushort sendY))
        {
            case ConsolePointerMoveAction.SendNow:
                pointerMoveFlushTimer?.Stop();
                input.SendPointer(sendX, sendY);
                break;
            case ConsolePointerMoveAction.Defer:
                ArmPointerMoveFlushTimer(pointerMovePacer.RemainingDelay(now));
                break;
            case ConsolePointerMoveAction.Drop:
                if (!pointerMovePacer.HasPending) pointerMoveFlushTimer?.Stop();
                break;
        }
    }

    private void FlushAbsolutePointerBeforeDiscreteEvent(IConsoleInput input, ushort x, ushort y)
    {
        pointerMoveFlushTimer?.Stop();
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (pointerMovePacer.TryFlushForDiscreteEvent(x, y, now, out ushort sendX, out ushort sendY))
        {
            var (cx, cy) = ClampToLiveScreen(sendX, sendY);
            input.SendPointer(cx, cy);
        }
    }

    private void FlushPendingAbsolutePointerMove(IConsoleInput? input = null)
    {
        pointerMoveFlushTimer?.Stop();
        input ??= Input;
        if (input == null || closing)
        {
            pointerMovePacer.Reset();
            return;
        }
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (pointerMovePacer.TryFlush(now, out ushort sendX, out ushort sendY))
        {
            var (cx, cy) = ClampToLiveScreen(sendX, sendY);
            input.SendPointer(cx, cy);
        }
    }

    private void SendPacedRelativePointerMove(IConsoleInput input, int dx, int dy)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        switch (relativePointerPacer.Submit(dx, dy, now, out short sendDx, out short sendDy))
        {
            case ConsolePointerMoveAction.SendNow:
                if (!relativePointerPacer.HasPending) relativeMoveFlushTimer?.Stop();
                else ArmRelativeMoveFlushTimer(relativePointerPacer.RemainingDelay(now));
                input.SendRelativePointer(sendDx, sendDy);
                break;
            case ConsolePointerMoveAction.Defer:
                ArmRelativeMoveFlushTimer(relativePointerPacer.RemainingDelay(now));
                break;
            case ConsolePointerMoveAction.Drop:
                if (!relativePointerPacer.HasPending) relativeMoveFlushTimer?.Stop();
                break;
        }
    }

    private void FlushPendingRelativePointerMove(IConsoleInput? input = null)
    {
        relativeMoveFlushTimer?.Stop();
        input ??= Input;
        if (input is not { SupportsRelativePointer: true } || closing)
        {
            relativePointerPacer.Reset();
            return;
        }
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        while (relativePointerPacer.TryFlush(now, out short sendDx, out short sendDy))
        {
            if (!input.SendRelativePointer(sendDx, sendDy)) break;
        }
    }

    private void FlushPendingPointerMoves(IConsoleInput? input = null)
    {
        if (relativeMouseActive) FlushPendingRelativePointerMove(input);
        else FlushPendingAbsolutePointerMove(input);
    }

    private void ResetPointerPacers()
    {
        pointerMoveFlushTimer?.Stop();
        pointerMovePacer.Reset();
        relativeMoveFlushTimer?.Stop();
        relativePointerPacer.Reset();
    }

    private void ArmPointerMoveFlushTimer(TimeSpan delay)
    {
        if (closing) return;
        if (pointerMoveFlushTimer == null)
        {
            pointerMoveFlushTimer = DispatcherQueue.CreateTimer();
            pointerMoveFlushTimer.IsRepeating = false;
            pointerMoveFlushTimer.Tick += OnPointerMoveFlushTick;
        }
        if (!pointerMoveFlushTimer.IsRunning)
        {
            pointerMoveFlushTimer.Interval = delay;
            pointerMoveFlushTimer.Start();
        }
    }

    private void ArmRelativeMoveFlushTimer(TimeSpan delay)
    {
        if (closing) return;
        if (relativeMoveFlushTimer == null)
        {
            relativeMoveFlushTimer = DispatcherQueue.CreateTimer();
            relativeMoveFlushTimer.IsRepeating = false;
            relativeMoveFlushTimer.Tick += OnRelativeMoveFlushTick;
        }
        if (!relativeMoveFlushTimer.IsRunning)
        {
            relativeMoveFlushTimer.Interval = delay;
            relativeMoveFlushTimer.Start();
        }
    }

    private void OnPointerMoveFlushTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (closing || relativeMouseActive)
        {
            pointerMovePacer.Reset();
            return;
        }
        FlushPendingAbsolutePointerMove();
    }

    private void OnRelativeMoveFlushTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (closing || !relativeMouseActive)
        {
            relativePointerPacer.Reset();
            return;
        }
        FlushPendingRelativePointerMove();
    }
}
