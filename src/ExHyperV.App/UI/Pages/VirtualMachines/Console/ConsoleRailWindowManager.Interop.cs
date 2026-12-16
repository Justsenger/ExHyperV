using System.Runtime.InteropServices;
using ExHyperV.Services;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal sealed partial class ConsoleRailWindowManager
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate nint WndProcDelegate(nint hwnd, uint msg, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassExW
    {
        public uint Size, Style;
        public nint WndProc;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? MenuName, ClassName;
        public nint SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg { public nint hwnd; public uint message; public nint wParam, lParam; public uint time; public Point pt; public uint lPrivate; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Size { public int Cx, Cy; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BlendFunction { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader { public uint Size; public int Width, Height; public ushort Planes, BitCount; public uint Compression, SizeImage; public int XPelsPerMeter, YPelsPerMeter; public uint ClrUsed, ClrImportant; }
    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo { [MarshalAs(UnmanagedType.Bool)] public bool IsIcon; public uint HotX, HotY; public nint MaskBitmap, ColorBitmap; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PaintStruct
    {
        public nint Hdc;
        [MarshalAs(UnmanagedType.Bool)] public bool Erase;
        public Rect PaintRect;
        [MarshalAs(UnmanagedType.Bool)] public bool Restore;
        [MarshalAs(UnmanagedType.Bool)] public bool IncUpdate;
        public ulong Reserved0, Reserved1, Reserved2, Reserved3;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetCurrentThreadId();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint GetModuleHandleW(string? name);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern ushort RegisterClassExW(ref WndClassExW wc);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string windowName, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyWindow(nint hwnd);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(nint hwnd, uint cmd);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(nint hwnd);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint hwnd);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(nint hwnd);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PeekMessageW(out Msg msg, nint hwnd, uint min, uint max, uint remove);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowTextW(nint hwnd, string text);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetMessageW(out Msg msg, nint hwnd, uint min, uint max);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool TranslateMessage(ref Msg msg);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint DispatchMessageW(ref Msg msg);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostThreadMessageW(uint threadId, uint msg, nint wParam, nint lParam);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    private static extern void PostQuitMessage(int exitCode);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SendMessageW(nint hwnd, uint msg, nint wParam, nint lParam);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint DefWindowProcW(nint hwnd, uint msg, nint wParam, nint lParam);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetSystemMetrics(int index);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetDC(nint hwnd);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    private static extern int ReleaseDC(nint hwnd, nint hdc);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern int GetDeviceCaps(nint hdc, int index);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern nint CreateCompatibleDC(nint hdc);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(nint hdc);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern nint CreateDIBSection(nint hdc, ref BitmapInfoHeader bmi, uint usage, out nint bits, nint section, uint offset);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern nint CreateBitmap(int w, int h, uint planes, uint bpp, nint bits);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("gdi32.dll", EntryPoint = "CreateBitmap", ExactSpelling = true)]
    private static extern nint CreateBitmapMask(int w, int h, uint planes, uint bpp, byte[] bits);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern nint SelectObject(nint hdc, nint obj);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(nint obj);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UpdateLayeredWindow(nint hwnd, nint dstDc, ref Point dstPos, ref Size size, nint srcDc, ref Point srcPos, uint key, ref BlendFunction blend, uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ClientToScreen(nint hwnd, ref Point pt);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetCursorPos(out Point pt);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetCapture(nint hwnd);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetCapture();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint WindowFromPoint(Point pt);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ReleaseCapture();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    private static extern short GetKeyState(int vk);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint LoadCursorW(nint instance, nint name);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetCursor(nint cursor);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint CreateIconIndirect(ref IconInfo iconInfo);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyIcon(nint hIcon);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDpiForWindow(nint hwnd);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    private static extern int SetWindowRgn(nint hwnd, nint rgn, [MarshalAs(UnmanagedType.Bool)] bool redraw);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern int CombineRgn(nint dst, nint src1, nint src2, int mode);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyCursor(nint hCursor);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    private static extern nuint SetTimer(nint hwnd, nuint idEvent, uint elapse, nint timerFunc);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool KillTimer(nint hwnd, nuint idEvent);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetLayeredWindowAttributes(nint hwnd, uint crKey, byte alpha, uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(nint hwnd, uint attr, ref int value, int size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint BeginPaint(nint hwnd, out PaintStruct ps);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EndPaint(nint hwnd, ref PaintStruct ps);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    private static extern int FillRect(nint hdc, ref Rect rect, nint brush);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern nint CreateSolidBrush(uint colorRef);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetClientRect(nint hwnd, out Rect rect);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool InvalidateRect(nint hwnd, nint rect, [MarshalAs(UnmanagedType.Bool)] bool erase);

    private sealed class ProxyWindow(uint windowId) : IDisposable
    {
        internal uint WindowId { get; } = windowId;
        internal nint Hwnd;
        internal nint HaloHwnd;
        internal uint OwnerWindowId;
        internal bool HasWindowOrder, HasStyleField, HasVisOffset, HasVisibilityField;
        internal uint RemoteStyle, RemoteExStyle, ShowState;
        internal int X, Y, Width, Height, VisOffsetX, VisOffsetY;
        internal string? Title;
        internal RailRect16[]? VisibilityRects;
        internal bool HasOwnSurface, UseGpuSurface, IsGpuHwnd, GpuAttached, Topmost, SnapStripSuppressed, WasHostMinimized, HostMinimizedLocally, PendingRestoreActivate;
        internal ConsoleRailHostShowTransition HostShowTransition;
        internal ConsoleRailGeometryGuard GeometryGuard;
        internal ConsoleRailFrameInset FrameInset;
        internal bool HasCalibratedFrameInset;
        internal int LearnedMinW, LearnedMinH;
        internal int SurfaceWidth, SurfaceHeight, CommittedX, CommittedY, CommittedW, CommittedH;
        internal int HaloX, HaloY, HaloW, HaloH, HaloHoleL, HaloHoleT, HaloHoleR, HaloHoleB;
        internal bool HaloVisible;
        internal byte[]? SurfacePixels;
        internal nint MemDc, DibBmp, OldBmp, DibBits;
        internal RailAppIdentity? AppIdentity;
        internal bool UsedFallbackIdentity, HasHighResIdentityIcon;
        internal ConsoleFileDropHost? DropHost;
        internal nint PendingBigIcon => ownedBigIcon;
        internal nint PendingSmallIcon => ownedSmallIcon;
        private int dibW, dibH;
        private nint ownedBigIcon, ownedSmallIcon;

        internal void EnsureDib(int w, int h)
        {
            if (w <= 0 || h <= 0) return;
            if (dibW == w && dibH == h && DibBmp != 0 && MemDc != 0) return;
            FreeDib();
            nint screenDc = GetDC(0);
            if (screenDc == 0) return;
            try
            {
                MemDc = CreateCompatibleDC(screenDc);
                if (MemDc == 0) return;
                var bmi = new BitmapInfoHeader
                {
                    Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                    Width = w,
                    Height = -h,
                    Planes = 1,
                    BitCount = 32,
                    Compression = 0
                };
                DibBmp = CreateDIBSection(MemDc, ref bmi, 0, out DibBits, 0, 0);
                if (DibBmp == 0) { FreeDib(); return; }
                OldBmp = SelectObject(MemDc, DibBmp);
                dibW = w;
                dibH = h;
            }
            finally
            {
                ReleaseDC(0, screenDc);
            }
        }

        internal void SetIcons(nint hBig, nint hSmall)
        {
            if (ownedBigIcon != 0) DestroyIcon(ownedBigIcon);
            if (ownedSmallIcon != 0 && ownedSmallIcon != ownedBigIcon) DestroyIcon(ownedSmallIcon);
            ownedBigIcon = hBig;
            ownedSmallIcon = hSmall;
        }

        internal void ReplaceIconSlot(bool isBig, nint icon)
        {
            if (isBig)
            {
                if (ownedBigIcon != 0 && ownedBigIcon != ownedSmallIcon) DestroyIcon(ownedBigIcon);
                ownedBigIcon = icon;
            }
            else
            {
                if (ownedSmallIcon != 0 && ownedSmallIcon != ownedBigIcon) DestroyIcon(ownedSmallIcon);
                ownedSmallIcon = icon;
            }
        }

        private void FreeDib()
        {
            if (MemDc != 0 && OldBmp != 0) SelectObject(MemDc, OldBmp);
            if (DibBmp != 0) DeleteObject(DibBmp);
            if (MemDc != 0) DeleteDC(MemDc);
            MemDc = DibBmp = OldBmp = DibBits = 0;
            dibW = dibH = 0;
        }

        internal void DisposeHwnd()
        {
            DropHost?.Dispose();
            DropHost = null;
            if (HaloHwnd != 0) { DestroyWindow(HaloHwnd); HaloHwnd = 0; }
            HaloVisible = false;
            HaloW = HaloH = 0;
            if (Hwnd != 0) { DestroyWindow(Hwnd); Hwnd = 0; }
            IsGpuHwnd = false;
            GpuAttached = false;
        }

        public void Dispose()
        {
            FreeDib();
            if (ownedBigIcon != 0) { DestroyIcon(ownedBigIcon); ownedBigIcon = 0; }
            if (ownedSmallIcon != 0) { DestroyIcon(ownedSmallIcon); ownedSmallIcon = 0; }
            DisposeHwnd();
        }
    }

    private static nint CreateCursorFromBgra(ConsoleCursor cursor)
    {
        int width = cursor.Width, height = cursor.Height;
        if (width is <= 0 or > 384 || height is <= 0 or > 384 ||
            cursor.HotX < 0 || cursor.HotX >= width ||
            cursor.HotY < 0 || cursor.HotY >= height ||
            cursor.Pixels.Length != width * height * 4)
            return 0;

        var bmi = new BitmapInfoHeader
        {
            Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
            Width = width,
            Height = -height,
            Planes = 1,
            BitCount = 32,
            Compression = 0
        };
        nint screenDc = GetDC(0);
        if (screenDc == 0) return 0;
        nint colorBmp = 0, maskBmp = 0;
        try
        {
            colorBmp = CreateDIBSection(screenDc, ref bmi, 0, out nint bits, 0, 0);
            if (colorBmp == 0 || bits == 0) return 0;

            int maskStride = ((width + 15) / 16) * 2;
            byte[] andMask = new byte[maskStride * height];
            byte[] premul = new byte[cursor.Pixels.Length];
            byte[] src = cursor.Pixels;
            for (int y = 0; y < height; y++)
            {
                int maskRow = y * maskStride;
                int pixelRow = y * width * 4;
                for (int x = 0; x < width; x++)
                {
                    int i = pixelRow + x * 4;
                    byte a = src[i + 3];
                    if (a == 0)
                    {
                        andMask[maskRow + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                    }
                    else if (a == 255)
                    {
                        premul[i] = src[i];
                        premul[i + 1] = src[i + 1];
                        premul[i + 2] = src[i + 2];
                        premul[i + 3] = 255;
                    }
                    else
                    {
                        premul[i] = (byte)((src[i] * a + 127) / 255);
                        premul[i + 1] = (byte)((src[i + 1] * a + 127) / 255);
                        premul[i + 2] = (byte)((src[i + 2] * a + 127) / 255);
                        premul[i + 3] = a;
                    }
                }
            }
            Marshal.Copy(premul, 0, bits, premul.Length);

            maskBmp = CreateBitmapMask(width, height, 1, 1, andMask);
            if (maskBmp == 0) return 0;
            var info = new IconInfo
            {
                IsIcon = false,
                HotX = (uint)cursor.HotX,
                HotY = (uint)cursor.HotY,
                MaskBitmap = maskBmp,
                ColorBitmap = colorBmp
            };
            return CreateIconIndirect(ref info);
        }
        finally
        {
            if (colorBmp != 0) DeleteObject(colorBmp);
            if (maskBmp != 0) DeleteObject(maskBmp);
            ReleaseDC(0, screenDc);
        }
    }

    private static nint CreateIconFromBgra(int width, int height, byte[] bgra)
    {
        var bmi = new BitmapInfoHeader
        {
            Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
            Width = width,
            Height = -height,
            Planes = 1,
            BitCount = 32,
            Compression = 0
        };
        nint screenDc = GetDC(0);
        if (screenDc == 0) return 0;
        nint colorBmp = 0, maskBmp = 0;
        try
        {
            colorBmp = CreateDIBSection(screenDc, ref bmi, 0, out nint bits, 0, 0);
            if (colorBmp == 0 || bits == 0) return 0;
            Marshal.Copy(bgra, 0, bits, bgra.Length);
            maskBmp = CreateBitmap(width, height, 1, 1, 0);
            if (maskBmp == 0) return 0;
            var info = new IconInfo { IsIcon = true, ColorBitmap = colorBmp, MaskBitmap = maskBmp };
            return CreateIconIndirect(ref info);
        }
        finally
        {
            if (colorBmp != 0) DeleteObject(colorBmp);
            if (maskBmp != 0) DeleteObject(maskBmp);
            ReleaseDC(0, screenDc);
        }
    }

    private static bool ApplyHaloRegion(nint halo, int w, int h, int holeL, int holeT, int holeR, int holeB)
    {
        nint outer = CreateRectRgn(0, 0, w, h);
        if (outer == 0) return false;
        nint inner = CreateRectRgn(holeL, holeT, holeR, holeB);
        if (inner == 0)
        {
            DeleteObject(outer);
            return false;
        }
        CombineRgn(outer, outer, inner, RgnDiff);
        DeleteObject(inner);
        if (SetWindowRgn(halo, outer, true) == 0)
        {
            DeleteObject(outer);
            return false;
        }
        return true;
    }

    private static bool CommitLayeredWindow(nint hwnd, nint memDc, int x, int y, int w, int h)
    {
        nint screenDc = GetDC(0);
        if (screenDc == 0) return false;
        try
        {
            var dstPos = new Point { X = x, Y = y };
            var size = new Size { Cx = w, Cy = h };
            var srcPos = new Point { X = 0, Y = 0 };
            var blend = new BlendFunction
            {
                BlendOp = AcSrcOver,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = AcSrcAlpha
            };
            return UpdateLayeredWindow(hwnd, screenDc, ref dstPos, ref size, memDc, ref srcPos, 0, ref blend, UlwAlpha);
        }
        finally
        {
            ReleaseDC(0, screenDc);
        }
    }
}
