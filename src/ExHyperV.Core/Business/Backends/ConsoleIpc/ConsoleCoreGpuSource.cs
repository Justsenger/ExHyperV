using System.Diagnostics;
using ExHyperV.Tools;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.ConsoleIpc;

using NativeTakeDelegate = Func<(long Adapter, ulong Epoch, long Sequence, ulong SlotDims, SafeFileHandle Handle, ulong ReadKey, ulong ReturnKey)?>;
using NativeBinderDelegate = Func<Action, (Func<(long Adapter, ulong Epoch, long Sequence, ulong SlotDims, SafeFileHandle Handle, ulong ReadKey, ulong ReturnKey)?> TakeLatest, Func<ulong> RequestCpu, Action Dispose)>;

internal sealed partial class ConsoleCoreGpuSource : IConsoleGpuSource
{
    private readonly NativeBinderDelegate binder;

    private ConsoleCoreGpuSource(NativeBinderDelegate binder) => this.binder = binder;

    internal static IConsoleGpuSource? Wrap(object? candidate)
    {
        if (candidate is IConsoleGpuSource direct) return direct;
        if (candidate is IServiceProvider sp &&
            sp.GetService(typeof(NativeBinderDelegate)) is NativeBinderDelegate binder)
            return new ConsoleCoreGpuSource(binder);
        return null;
    }

    public IConsoleGpuDelivery OpenDelivery() => new Delivery(binder);

    private sealed class Delivery : IConsoleGpuDelivery
    {
        private readonly NativeTakeDelegate take;
        private readonly Func<ulong> requestCpu;
        private readonly Action close;
        private readonly KeyedMutexGuard mutexGuard;
        private int disposed;

        public event Action? Available;

        internal Delivery(NativeBinderDelegate binder)
        {
            (take, requestCpu, close) = binder(() => Available?.Invoke());
            mutexGuard = new KeyedMutexGuard(() => Volatile.Read(ref disposed) == 0 ? requestCpu() : 0UL);
        }

        public ConsoleGpuFrame? TakeLatest()
        {
            if (Volatile.Read(ref disposed) != 0) return null;
            if (take() is not { } f) return null;
            int slot = (ushort)(f.SlotDims & 0xFFFFu);
            int width = (int)((f.SlotDims >> 16) & 0xFFFFu);
            int height = (int)((f.SlotDims >> 32) & 0xFFFFu);
            bool isRefinement = (f.SlotDims & (1UL << 48)) != 0;
            var frame = new ConsoleGpuFrame(f.Adapter, f.Epoch, slot, f.Sequence, width, height, f.Handle, f.ReadKey, f.ReturnKey, isRefinement);
            if (f.ReadKey != f.ReturnKey && !f.Handle.IsInvalid && !f.Handle.IsClosed && mutexGuard.TryRetain())
            {
                frame.SetDisposeFallback(() => mutexGuard.ReturnIfUnclaimedAndRelease(frame));
            }
            return frame;
        }

        public ulong RequestCpu() => requestCpu();

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                try { close(); }
                finally { mutexGuard.ReleaseReference(); }
            }
        }
    }

    // Ensures a handed-out KeyedMutex slot is returned to ReturnKey if a consumer disposes
    // ConsoleGpuFrame before performing AcquireSync(ReadKey) -> ReleaseSync(ReturnKey).
    internal sealed unsafe partial class KeyedMutexGuard(Func<ulong> fallbackRequestCpu)
    {
        private const int KeyedMutexReturnWaitMs = 16;
        private static readonly Guid IidID3D11Device1 = new("a04bfb29-08ef-43d6-a49c-a9bdbdcbe686");
        private static readonly Guid IidID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
        private static readonly Guid IidIDXGIKeyedMutex = new("9d8e1289-d7b3-465f-8126-250e349af85d");

        private readonly object gate = new();
        private readonly Dictionary<int, (nint Texture, nint Mutex)> cachedSlots = [];
        private int refs = 1;
        private long cachedAdapter;
        private ulong cachedEpoch;
        private nint device, context, device1;

        internal bool TryRetain()
        {
            lock (gate)
            {
                if (refs <= 0) return false;
                refs++;
                return true;
            }
        }

        internal void ReturnIfUnclaimedAndRelease(ConsoleGpuFrame frame)
        {
            bool fallbackToCpu = false;
            try
            {
                if (!frame.IsSlotReturned && !frame.Texture.IsInvalid && !frame.Texture.IsClosed && frame.ReadKey != frame.ReturnKey)
                {
                    lock (gate)
                    {
                        if (!TryReturnSlotLocked(frame.AdapterLuid, frame.Epoch, frame.Slot, frame.Texture, frame.ReadKey, frame.ReturnKey))
                            fallbackToCpu = true;
                    }
                }
            }
            finally
            {
                ReleaseReference();
            }

            if (fallbackToCpu)
            {
                try { _ = fallbackRequestCpu(); }
                catch (Exception ex) { CoreDiagnostics.Report("ConsoleGpuCpuFallbackFailed", TraceEventType.Warning, error: ex); }
            }
        }

        internal void ReleaseReference()
        {
            lock (gate)
            {
                if (--refs != 0) return;
                TearDownDeviceLocked();
            }
        }

        private bool TryReturnSlotLocked(
            long adapterLuid,
            ulong epoch,
            int slot,
            SafeFileHandle textureHandle,
            ulong readKey,
            ulong returnKey)
        {
            if (slot is < 0 or >= 64) return false;
            if (!EnsureDeviceLocked(adapterLuid)) return false;

            if (cachedEpoch != epoch)
            {
                ClearSlotsLocked();
                cachedEpoch = epoch;
            }

            if (!cachedSlots.TryGetValue(slot, out var entry))
            {
                if (!OpenSlotLocked(textureHandle, out entry)) return false;
                cachedSlots[slot] = entry;
            }

            // Consumer never marked ReleaseSync(ReturnKey). Wait up to 16ms for producer GPU completion
            // before handing the slot back to ReturnKey; any remaining timeout/abandonment falls back to CPU.
            int acquireHr = ((delegate* unmanaged[Stdcall]<nint, ulong, uint, int>)Slot(entry.Mutex, 8))(entry.Mutex, readKey, KeyedMutexReturnWaitMs);
            if (acquireHr == 0)
            {
                int releaseHr = ((delegate* unmanaged[Stdcall]<nint, ulong, int>)Slot(entry.Mutex, 9))(entry.Mutex, returnKey);
                return releaseHr >= 0;
            }

            return false;
        }

        private bool EnsureDeviceLocked(long adapterLuid)
        {
            if (device != 0 && device1 != 0 && cachedAdapter == adapterLuid) return true;
            TearDownDeviceLocked();

            int hr = -1;
            nint dev = 0, ctx = 0;
            if (adapterLuid != 0)
            {
                nint selected = ConsoleGpuAdapter.Open(adapterLuid);
                if (selected != 0)
                {
                    try
                    {
                        hr = D3D11CreateDevice(selected, 0, 0, 0x20, 0, 0, 7, &dev, 0, &ctx);
                    }
                    finally { ReleaseCom(ref selected); }
                }
            }

            if (hr < 0)
            {
                hr = D3D11CreateDevice(0, 1, 0, 0x20, 0, 0, 7, &dev, 0, &ctx);
                if (hr < 0)
                    hr = D3D11CreateDevice(0, 5, 0, 0x20, 0, 0, 7, &dev, 0, &ctx);
            }

            if (hr < 0 || dev == 0)
            {
                ReleaseCom(ref ctx);
                ReleaseCom(ref dev);
                return false;
            }

            Guid dev1Id = IidID3D11Device1;
            nint dev1 = 0;
            if (((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(dev, 0))(dev, &dev1Id, &dev1) < 0 || dev1 == 0)
            {
                ReleaseCom(ref dev1);
                ReleaseCom(ref ctx);
                ReleaseCom(ref dev);
                return false;
            }

            device = dev;
            context = ctx;
            device1 = dev1;
            cachedAdapter = adapterLuid;
            return true;
        }

        private bool OpenSlotLocked(SafeFileHandle handle, out (nint Texture, nint Mutex) result)
        {
            result = default;
            nint tex = 0, mtx = 0;
            bool retained = false;
            try
            {
                handle.DangerousAddRef(ref retained);
                Guid texId = IidID3D11Texture2D;
                int hr = ((delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)Slot(device1, 48))(
                    device1, handle.DangerousGetHandle(), &texId, &tex);
                if (hr < 0 || tex == 0) return false;

                Guid mtxId = IidIDXGIKeyedMutex;
                hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(tex, 0))(tex, &mtxId, &mtx);
                if (hr < 0 || mtx == 0) return false;

                result = (tex, mtx);
                tex = mtx = 0;
                return true;
            }
            finally
            {
                if (retained) handle.DangerousRelease();
                ReleaseCom(ref mtx);
                ReleaseCom(ref tex);
            }
        }

        private void ClearSlotsLocked()
        {
            foreach (var (tex, mtx) in cachedSlots.Values)
            {
                nint m = mtx, t = tex;
                ReleaseCom(ref m);
                ReleaseCom(ref t);
            }
            cachedSlots.Clear();
            cachedEpoch = 0;
        }

        private void TearDownDeviceLocked()
        {
            ClearSlotsLocked();
            ReleaseCom(ref device1);
            ReleaseCom(ref context);
            ReleaseCom(ref device);
            cachedAdapter = 0;
        }

        private static nint Slot(nint obj, int index) => (*(nint**)obj)[index];

        private static void ReleaseCom(ref nint obj)
        {
            nint ptr = obj;
            if (ptr == 0) return;
            obj = 0;
            _ = ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(ptr, 2))(ptr);
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [LibraryImport("d3d11.dll")]
        private static partial int D3D11CreateDevice(
            nint adapter,
            uint driverType,
            nint software,
            uint flags,
            nint featureLevels,
            uint featureLevelCount,
            uint sdkVersion,
            nint* device,
            nint featureLevel,
            nint* immediateContext);
    }
}
