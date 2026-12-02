using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

// Subclasses the console HWND to read Win32 Raw Input mouse deltas and clip the host cursor
// while automatic relative mouse mode is active for Enhanced Session 3D/FPS workloads.
internal sealed unsafe partial class ConsoleRelativeMouseHost : IDisposable
{
    private const nuint SubclassId = 0x45584856; // "EXHV"
    private const uint WmInput = 0x00FF;
    private const uint WmActivate = 0x0006;
    private const uint WmSetCursor = 0x0020;
    private const uint RidInput = 0x10000003;
    private const uint RimTypeMouse = 0;
    private const ushort MouseMoveAbsolute = 0x0001;
    private const uint RidevRemove = 0x00000001;

    private readonly nint hwnd;
    private readonly Action<int, int> onDelta;
    private readonly Action onDeactivated;
    private readonly GCHandle selfHandle;
    private readonly List<nint> childHwnds = [];
    private bool subclassed, active, disposed;
    private int cursorHideCount;

    internal ConsoleRelativeMouseHost(nint hwnd, Action<int, int> onDelta, Action onDeactivated)
    {
        this.hwnd = hwnd;
        this.onDelta = onDelta;
        this.onDeactivated = onDeactivated;
        selfHandle = GCHandle.Alloc(this);
        if (hwnd != 0)
            subclassed = SetWindowSubclass(hwnd, &SubclassProc, SubclassId, unchecked((nuint)GCHandle.ToIntPtr(selfHandle)));
    }

    internal bool IsActive => active && !disposed;

    internal bool SetActive(bool enable, int clipLeft = 0, int clipTop = 0, int clipRight = 0, int clipBottom = 0)
    {
        if (disposed || hwnd == 0 || !subclassed) return false;
        if (enable)
        {
            if (clipRight <= clipLeft || clipBottom <= clipTop) return false;
            EnsureBridgeSubclassed();
            var rid = new RawInputDevice { UsagePage = 0x01, Usage = 0x02, Flags = 0, Target = hwnd };
            if (!RegisterRawInputDevices(&rid, 1, (uint)sizeof(RawInputDevice)))
                return false;
            var rect = new Rect { Left = clipLeft, Top = clipTop, Right = clipRight, Bottom = clipBottom };
            if (!ClipCursor(&rect))
            {
                UnregisterRawInput();
                return false;
            }
            active = true;
            do { cursorHideCount++; } while (ShowCursor(false) >= 0);
            SetCursor(0);
            return true;
        }

        if (!active) return true;
        active = false;
        ClipCursor(null);
        UnregisterRawInput();
        while (cursorHideCount > 0)
        {
            ShowCursor(true);
            cursorHideCount--;
        }
        return true;
    }

    private void EnsureBridgeSubclassed()
    {
        if (hwnd == 0 || disposed) return;
        EnumChildWindows(hwnd, &EnumChildProc, GCHandle.ToIntPtr(selfHandle));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int EnumChildProc(nint child, nint lParam)
    {
        if (lParam != 0 && GCHandle.FromIntPtr(lParam).Target is ConsoleRelativeMouseHost host && !host.disposed)
        {
            if (child != 0 && !host.childHwnds.Contains(child) &&
                SetWindowSubclass(child, &SubclassProc, SubclassId + 1, unchecked((nuint)GCHandle.ToIntPtr(host.selfHandle))))
            {
                host.childHwnds.Add(child);
            }
        }
        return 1;
    }

    internal void UpdateClipRect(int clipLeft, int clipTop, int clipRight, int clipBottom)
    {
        if (!active || disposed || clipRight <= clipLeft || clipBottom <= clipTop) return;
        var rect = new Rect { Left = clipLeft, Top = clipTop, Right = clipRight, Bottom = clipBottom };
        ClipCursor(&rect);
    }

    internal static bool TryGetCursorScreenPos(out int x, out int y)
    {
        Point pt;
        if (GetCursorPos(&pt)) { x = pt.X; y = pt.Y; return true; }
        x = y = 0;
        return false;
    }

    internal static bool TryClientToScreen(nint hwnd, int clientX, int clientY, out int screenX, out int screenY)
    {
        var pt = new Point { X = clientX, Y = clientY };
        if (hwnd != 0 && ClientToScreen(hwnd, &pt)) { screenX = pt.X; screenY = pt.Y; return true; }
        screenX = screenY = 0;
        return false;
    }

    public void Dispose()
    {
        if (disposed) return;
        SetActive(false);
        disposed = true;
        foreach (nint child in childHwnds)
            RemoveWindowSubclass(child, &SubclassProc, SubclassId + 1);
        childHwnds.Clear();
        if (subclassed && hwnd != 0)
        {
            RemoveWindowSubclass(hwnd, &SubclassProc, SubclassId);
            subclassed = false;
        }
        if (selfHandle.IsAllocated) selfHandle.Free();
    }

    private void UnregisterRawInput()
    {
        var rid = new RawInputDevice { UsagePage = 0x01, Usage = 0x02, Flags = RidevRemove, Target = 0 };
        RegisterRawInputDevices(&rid, 1, (uint)sizeof(RawInputDevice));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint SubclassProc(nint hwnd, uint msg, nuint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData)
    {
        if (dwRefData != 0 && GCHandle.FromIntPtr((nint)dwRefData).Target is ConsoleRelativeMouseHost host && !host.disposed)
        {
            if (msg == WmSetCursor && host.active)
            {
                SetCursor(0);
                return 1;
            }
            if (uIdSubclass == SubclassId)
            {
                if (msg == WmActivate && ((uint)wParam & 0xFFFF) == 0 && host.active)
                {
                    host.SetActive(false);
                    host.onDeactivated();
                }
                else if (msg == WmInput && host.active)
                {
                    host.HandleRawInput(lParam);
                }
            }
        }
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    private void HandleRawInput(nint hRawInput)
    {
        uint size = 0;
        if (GetRawInputData(hRawInput, RidInput, null, &size, (uint)sizeof(RawInputHeader)) != 0 || size == 0 || size > 128)
            return;
        byte* buffer = stackalloc byte[(int)size];
        if (GetRawInputData(hRawInput, RidInput, buffer, &size, (uint)sizeof(RawInputHeader)) != size)
            return;
        var raw = (RawInput*)buffer;
        if (raw->Header.Type != RimTypeMouse) return;
        if ((raw->Mouse.Flags & MouseMoveAbsolute) != 0) return;
        int dx = raw->Mouse.LastX;
        int dy = raw->Mouse.LastY;
        if (dx != 0 || dy != 0) onDelta(dx, dy);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort UsagePage, Usage;
        public uint Flags;
        public nint Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        public uint Type, Size;
        public nint Device;
        public nuint WParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawMouse
    {
        public ushort Flags;
        public ushort Pad;
        public uint Buttons;
        public uint RawButtons;
        public int LastX, LastY;
        public uint ExtraInformation;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInput
    {
        public RawInputHeader Header;
        public RawMouse Mouse;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowSubclass(
        nint hWnd,
        delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nuint, nuint, nint> pfnSubclass,
        nuint uIdSubclass,
        nuint dwRefData);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RemoveWindowSubclass(
        nint hWnd,
        delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nuint, nuint, nint> pfnSubclass,
        nuint uIdSubclass);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("comctl32.dll")]
    private static partial nint DefSubclassProc(nint hWnd, uint uMsg, nuint wParam, nint lParam);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterRawInputDevices(RawInputDevice* pRawInputDevices, uint uiNumDevices, uint cbSize);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial uint GetRawInputData(nint hRawInput, uint uiCommand, void* pData, uint* pcbSize, uint cbSizeHeader);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ClipCursor(Rect* lpRect);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(Point* lpPoint);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ClientToScreen(nint hWnd, Point* lpPoint);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial nint SetCursor(nint hCursor);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial int ShowCursor([MarshalAs(UnmanagedType.Bool)] bool bShow);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumChildWindows(
        nint hWndParent,
        delegate* unmanaged[Stdcall]<nint, nint, int> lpEnumFunc,
        nint lParam);
}
