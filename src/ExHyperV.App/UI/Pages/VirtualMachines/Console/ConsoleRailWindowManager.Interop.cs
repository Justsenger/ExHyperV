using System.Runtime.InteropServices;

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
}
