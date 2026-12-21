using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;
using WinRT;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal sealed partial class HostCursorGrid : Grid
{
    public HostCursorGrid() => ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Arrow);
}

internal sealed partial class ConsoleSurface : UserControl
{
    private static readonly Guid InputCursorStaticsInteropIid = new("ac6f5065-90c4-46ce-beb7-05e138e54117");
    private readonly InputCursor viewerCursor = InputSystemCursor.Create(InputSystemCursorShape.Arrow);
    private InputCursor? blankCursor;
    private sealed class CursorHandle : Microsoft.Win32.SafeHandles.SafeHandleZeroOrMinusOneIsInvalid
    {
        private readonly bool icon;
        internal CursorHandle(nint cursor, bool icon) : base(true) { this.icon = icon; SetHandle(cursor); }
        protected override bool ReleaseHandle() => icon ? DestroyIcon(handle) : DestroyCursor(handle);
    }

    private const int CursorCacheCapacity = 24;
    private const long CursorBaseSizeTtlMs = 5000;
    private const uint CursorCreationScalingNone = 1;
    private static readonly nint SetThreadCursorCreationScalingProc = ResolveSetThreadCursorCreationScaling();
    private static long cachedCursorBaseTick = long.MinValue;
    private static int cachedCursorBaseSize = 32;

    private readonly record struct CursorCacheKey(
        int Width, int Height, int HotX, int HotY,
        int ScaledWidth, int ScaledHeight, int ScaledHotX, int ScaledHotY,
        ulong PixelHash, int PixelLength);

    private sealed class CachedCursor(CursorCacheKey key, byte[] sourcePixels, CursorHandle handle, InputCursor cursor)
    {
        internal CursorCacheKey Key { get; } = key;
        internal byte[] SourcePixels { get; } = sourcePixels;
        internal CursorHandle Handle { get; } = handle;
        internal InputCursor Cursor { get; } = cursor;
    }

    private CursorHandle? blankHandle;
    private readonly List<CachedCursor> cursorCache = new(CursorCacheCapacity);
    private readonly List<CursorHandle> retiredHandles = [];
    internal nint BlankCursorHandle => blankHandle is { IsInvalid: false, IsClosed: false } h ? h.DangerousGetHandle() : 0;

    public ConsoleSurface()
    {
        Unloaded += (_, _) =>
        {
            ResetCursor();
            DisposeCursorCache();
            foreach (var handle in retiredHandles) handle.Dispose();
            retiredHandles.Clear();
            blankCursor?.Dispose();
            blankCursor = null;
            blankHandle?.Dispose();
            blankHandle = null;
        };
    }

    public void SetBlankCursor(bool enabled)
    {
        var target = enabled ? (blankCursor ??= CreateBlankCursor()) : viewerCursor;
        if (!ReferenceEquals(ProtectedCursor, target))
            ProtectedCursor = target;
    }

    internal static double GetDpiScaleForWindow(nint hwnd)
    {
        if (hwnd == 0) return 1.0;
        uint dpi = GetDpiForWindow(hwnd);
        return dpi >= 96 ? dpi / 96.0 : 1.0;
    }

    internal static bool SupportsThreadCursorCreationScaling => SetThreadCursorCreationScalingProc != 0;

    private static nint ResolveSetThreadCursorCreationScaling()
    {
        if (!NativeLibrary.TryLoad("user32.dll", typeof(ConsoleSurface).Assembly, DllImportSearchPath.System32, out nint user32))
            return 0;
        return NativeLibrary.TryGetExport(user32, "SetThreadCursorCreationScaling", out nint proc) ? proc : 0;
    }

    private static unsafe uint TrySetThreadCursorCreationScaling(uint cursorDpi)
    {
        nint proc = SetThreadCursorCreationScalingProc;
        return proc != 0
            ? ((delegate* unmanaged[Stdcall]<uint, uint>)proc)(cursorDpi)
            : 0;
    }

    internal static double GetHostCursorFactor(double hostRasterScale)
    {
        double safe = hostRasterScale > 0 ? hostRasterScale : 1.0;
        uint dpi = (uint)Math.Clamp(Math.Round(96.0 * safe), 96, 480);
        int smCursor = GetSystemMetricsForDpi(13, dpi);
        int baseSize = ReadCursorBaseSize();
        return ConsoleDisplayPolicy.ComputeHostCursorFactor(safe, smCursor, baseSize);
    }

    internal static double GetNativeHostCursorFactor(double hostRasterScale)
    {
        double safe = hostRasterScale > 0 ? hostRasterScale : 1.0;
        uint dpi = (uint)Math.Clamp(Math.Round(96.0 * safe), 96, 480);
        int monitorMetrics = GetSystemMetricsForDpi(13, dpi);
        int baseSize = ReadCursorBaseSize();
        double monitorFactor = ConsoleDisplayPolicy.ComputeHostCursorFactor(safe, monitorMetrics, baseSize);
        if (SupportsThreadCursorCreationScaling)
            return monitorFactor;
        int systemMetrics = GetSystemMetrics(13);
        return ConsoleDisplayPolicy.ComputeNativeCursorCreationFactor(
            monitorFactor, monitorMetrics, systemMetrics, threadScalingDisabled: false);
    }

    private static int ReadCursorBaseSize()
    {
        long now = Environment.TickCount64;
        long last = Volatile.Read(ref cachedCursorBaseTick);
        if (last != long.MinValue && unchecked(now - last) < CursorBaseSizeTtlMs)
            return Volatile.Read(ref cachedCursorBaseSize);

        const uint RrfRtRegDword = 0x00000010;
        nint hKeyCurrentUser = unchecked((nint)0x80000001u);
        uint value = 0;
        uint size = sizeof(uint);
        int result = RegGetValueW(hKeyCurrentUser, @"Control Panel\Cursors", "CursorBaseSize",
            RrfRtRegDword, out _, out value, ref size) == 0
            ? unchecked((int)value)
            : 32;
        Volatile.Write(ref cachedCursorBaseSize, result);
        Volatile.Write(ref cachedCursorBaseTick, now);
        return result;
    }

    private static ulong ComputePixelHash(byte[] pixels)
    {
        ulong hash = 14695981039346656037ul;
        foreach (byte b in pixels)
        {
            hash ^= b;
            hash *= 1099511628211ul;
        }
        return hash;
    }

    public void SetRemoteCursor(int width, int height, int hotX, int hotY, byte[]? bgraPixels,
        double hostRasterScale = 1.0, double guestScale = 1.0)
    {
        if (bgraPixels == null || width <= 0 || height <= 0 || width > 384 || height > 384
            || hotX < 0 || hotY < 0 || hotX >= width || hotY >= height
            || bgraPixels.Length != width * height * 4)
        {
            SetBlankCursor(true);
            return;
        }

        var metrics = ConsoleDisplayPolicy.ComputeCursorMetrics(
            width, height, hotX, hotY, hostRasterScale, GetNativeHostCursorFactor(hostRasterScale), guestScale);
        var key = new CursorCacheKey(
            width, height, hotX, hotY,
            metrics.Width, metrics.Height, metrics.HotX, metrics.HotY,
            ComputePixelHash(bgraPixels), bgraPixels.Length);

        for (int i = 0; i < cursorCache.Count; i++)
        {
            var entry = cursorCache[i];
            if (entry.Key != key || !entry.SourcePixels.AsSpan().SequenceEqual(bgraPixels)) continue;
            if (i > 0)
            {
                cursorCache.RemoveAt(i);
                cursorCache.Insert(0, entry);
            }
            if (!ReferenceEquals(ProtectedCursor, entry.Cursor))
                ProtectedCursor = entry.Cursor;
            return;
        }

        byte[] scaled = ConsoleDisplayPolicy.ScaleBgraCursor(width, height, bgraPixels, metrics.Width, metrics.Height);

        var (handle, cursor) = CreateRemoteCursor(metrics.Width, metrics.Height, metrics.HotX, metrics.HotY, scaled);
        if (cursor == null || handle == 0)
        {
            if (handle != 0) DestroyIcon(handle);
            ResetCursor();
            return;
        }

        var owner = new CursorHandle(handle, true);
        try { ProtectedCursor = cursor; }
        catch { owner.Dispose(); throw; }
        byte[] copy = GC.AllocateUninitializedArray<byte>(bgraPixels.Length);
        Buffer.BlockCopy(bgraPixels, 0, copy, 0, bgraPixels.Length);
        cursorCache.Insert(0, new CachedCursor(key, copy, owner, cursor));
        while (cursorCache.Count > CursorCacheCapacity)
        {
            int tail = cursorCache.Count - 1;
            var evicted = cursorCache[tail];
            cursorCache.RemoveAt(tail);
            if (!ReferenceEquals(ProtectedCursor, evicted.Cursor))
            {
                evicted.Cursor.Dispose();
                var old = evicted.Handle;
                retiredHandles.Add(old);
                void ReleaseOld()
                {
                    if (retiredHandles.Remove(old)) old.Dispose();
                }
                if (DispatcherQueue?.TryEnqueue(ReleaseOld) != true) ReleaseOld();
            }
        }
    }

    public void ResetCursor()
    {
        if (!ReferenceEquals(ProtectedCursor, viewerCursor))
            ProtectedCursor = viewerCursor;
    }

    private void DisposeCursorCache()
    {
        foreach (var entry in cursorCache)
        {
            if (!ReferenceEquals(ProtectedCursor, entry.Cursor))
                entry.Cursor.Dispose();
            entry.Handle.Dispose();
        }
        cursorCache.Clear();
    }

    private InputCursor? CreateBlankCursor()
    {
        try
        {
            int width = Math.Max(1, GetSystemMetrics(13));
            int height = Math.Max(1, GetSystemMetrics(14));
            int stride = ((width + 15) / 16) * 2;
            byte[] andMask = new byte[stride * height];
            byte[] xorMask = new byte[stride * height];
            Array.Fill(andMask, (byte)0xFF);

            uint previousScaling = TrySetThreadCursorCreationScaling(CursorCreationScalingNone);
            try
            {
                var owner = new CursorHandle(CreateCursor(0, 0, 0, width, height, andMask, xorMask), false);
                var cursor = CreateInputCursor(owner.DangerousGetHandle());
                if (cursor == null) owner.Dispose();
                else blankHandle = owner;
                return cursor;
            }
            finally
            {
                if (previousScaling != 0) TrySetThreadCursorCreationScaling(previousScaling);
            }
        }
        catch
        {
            return null;
        }
    }

    private static unsafe (nint Handle, InputCursor? Cursor) CreateRemoteCursor(int width, int height, int hotX, int hotY, byte[] bgraPixels)
    {
        nint colorBitmap = 0, maskBitmap = 0, cursorHandle = 0;
        try
        {
            var header = new BitmapInfoHeader
            {
                Size = (uint)sizeof(BitmapInfoHeader),
                Width = width,
                Height = -height,
                Planes = 1,
                BitCount = 32,
                Compression = 0
            };
            colorBitmap = CreateDIBSection(0, ref header, 0, out nint bitsPtr, 0, 0);
            if (colorBitmap == 0 || bitsPtr == 0) return (0, null);

            int maskStride = ((width + 15) / 16) * 2;
            byte[] andMask = new byte[maskStride * height];
            byte* dest = (byte*)bitsPtr;
            for (int y = 0; y < height; y++)
            {
                int maskRow = y * maskStride;
                int pixelRow = y * width * 4;
                for (int x = 0; x < width; x++)
                {
                    int i = pixelRow + x * 4;
                    byte a = bgraPixels[i + 3];
                    if (a == 0)
                    {
                        dest[i] = dest[i + 1] = dest[i + 2] = dest[i + 3] = 0;
                        andMask[maskRow + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                    }
                    else if (a == 255)
                    {
                        dest[i] = bgraPixels[i];
                        dest[i + 1] = bgraPixels[i + 1];
                        dest[i + 2] = bgraPixels[i + 2];
                        dest[i + 3] = 255;
                    }
                    else
                    {
                        dest[i] = (byte)((bgraPixels[i] * a + 127) / 255);
                        dest[i + 1] = (byte)((bgraPixels[i + 1] * a + 127) / 255);
                        dest[i + 2] = (byte)((bgraPixels[i + 2] * a + 127) / 255);
                        dest[i + 3] = a;
                    }
                }
            }

            maskBitmap = CreateBitmap(width, height, 1, 1, andMask);
            if (maskBitmap == 0) return (0, null);

            var info = new IconInfo { IconFlag = 0, HotX = hotX, HotY = hotY, Mask = maskBitmap, Color = colorBitmap };
            uint previousScaling = TrySetThreadCursorCreationScaling(CursorCreationScalingNone);
            InputCursor? inputCursor;
            try
            {
                cursorHandle = CreateIconIndirect(ref info);
                if (cursorHandle == 0) return (0, null);

                // WinUI's CreateFromHCursor clones custom HCURSORs via CopyImage(IMAGE_CURSOR),
                // which unconditionally runs user32!CreateDpiCursors unless thread scaling is NONE.
                inputCursor = CreateInputCursor(cursorHandle);
            }
            finally
            {
                if (previousScaling != 0) TrySetThreadCursorCreationScaling(previousScaling);
            }
            if (inputCursor == null)
            {
                DestroyIcon(cursorHandle);
                return (0, null);
            }
            return (cursorHandle, inputCursor);
        }
        catch
        {
            if (cursorHandle != 0) DestroyIcon(cursorHandle);
            return (0, null);
        }
        finally
        {
            if (maskBitmap != 0) DeleteObject(maskBitmap);
            if (colorBitmap != 0) DeleteObject(colorBitmap);
        }
    }

    private static unsafe InputCursor? CreateInputCursor(nint handle)
    {
        if (handle == 0) return null;
        try
        {
            using var factory = ActivationFactory.Get("Microsoft.UI.Input.InputCursor", InputCursorStaticsInteropIid);
            nint factoryPtr = factory.ThisPtr;
            nint cursorAbi = 0;
            int hr = ((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)(*(nint**)factoryPtr)[6])(
                factoryPtr, handle, &cursorAbi);
            if (hr < 0 || cursorAbi == 0) return null;
            try
            {
                return InputCursor.FromAbi(cursorAbi);
            }
            finally
            {
                Marshal.Release(cursorAbi);
            }
        }
        catch
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ClrUsed, ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public int IconFlag, HotX, HotY;
        public nint Mask, Color;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int nIndex);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetricsForDpi(int nIndex, uint dpi);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegGetValueW(
        nint hkey, string? lpSubKey, string? lpValue, uint dwFlags,
        out uint pdwType, out uint pvData, ref uint pcbData);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial nint CreateCursor(
        nint hInst, int xHotSpot, int yHotSpot, int nWidth, int nHeight,
        ReadOnlySpan<byte> pvAndPlane, ReadOnlySpan<byte> pvXorPlane);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial nint CreateIconIndirect(ref IconInfo piconinfo);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint hIcon);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyCursor(nint cursor);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("gdi32.dll")]
    private static partial nint CreateDIBSection(
        nint hdc, ref BitmapInfoHeader pbmi, uint usage, out nint ppvBits, nint hSection, uint offset);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("gdi32.dll")]
    private static partial nint CreateBitmap(
        int nWidth, int nHeight, uint nPlanes, uint nBitCount, ReadOnlySpan<byte> lpBits);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint ho);
}
