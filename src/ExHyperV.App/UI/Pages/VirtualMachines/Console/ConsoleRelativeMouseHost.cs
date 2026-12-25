using System.Diagnostics;
using ExHyperV.App.Diagnostics;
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
    private const int IdcArrow = 32512;
    private readonly nint arrowCursor = LoadCursorW(0, IdcArrow);
    private readonly Action? onNonClientInteraction, onNonClientHover;
    private readonly Func<bool>? isPointerOverGuest;
    private readonly Func<nint>? getBlankCursorHandle;
    private readonly GCHandle selfHandle;
    private readonly List<nint> childHwnds = [];
    private bool subclassed, active, disposed;
    private int cursorHideCount;

    internal ConsoleRelativeMouseHost(nint hwnd, Action<int, int> onDelta, Action onDeactivated,
        Action? onNonClientInteraction = null, Func<bool>? isPointerOverGuest = null,
        Func<nint>? getBlankCursorHandle = null, Action? onNonClientHover = null)
    {
        this.hwnd = hwnd;
        this.onDelta = onDelta;
        this.onDeactivated = onDeactivated;
        this.onNonClientInteraction = onNonClientInteraction;
        this.onNonClientHover = onNonClientHover;
        this.isPointerOverGuest = isPointerOverGuest;
        this.getBlankCursorHandle = getBlankCursorHandle;
        selfHandle = GCHandle.Alloc(this);
        if (hwnd != 0)
            subclassed = SetWindowSubclass(hwnd, &SubclassProc, SubclassId, unchecked((nuint)GCHandle.ToIntPtr(selfHandle)));
        if (subclassed) EnsureBridgeSubclassed();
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
        if (arrowCursor != 0) SetCursor(arrowCursor);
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
        try
        {
            if (lParam != 0 && GCHandle.FromIntPtr(lParam).Target is ConsoleRelativeMouseHost host && !host.disposed)
            {
                if (child != 0 && !host.childHwnds.Contains(child) &&
                    SetWindowSubclass(child, &SubclassProc, SubclassId + 1, unchecked((nuint)GCHandle.ToIntPtr(host.selfHandle))))
                {
                    host.childHwnds.Add(child);
                }
            }
        }
        catch (Exception ex) { AppDiagnostics.FailureOnce("Console", "MouseChildHookFailed", ex, TraceEventType.Warning); }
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

    internal static bool TryScreenToClient(nint hwnd, int screenX, int screenY, out int x, out int y)
    {
        var pt = new Point { X = screenX, Y = screenY };
        if (hwnd != 0 && ScreenToClient(hwnd, &pt) != 0) { x = pt.X; y = pt.Y; return true; }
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
        try
        {
            if (dwRefData != 0 && GCHandle.FromIntPtr((nint)dwRefData).Target is ConsoleRelativeMouseHost host && !host.disposed)
            {
                if (msg == WmSetCursor)
                {
                    if (host.active) { SetCursor(0); return 1; }
                    int hit = unchecked((short)(lParam & 0xffff));
                    if (IsCaption(hit) && host.arrowCursor != 0) { SetCursor(host.arrowCursor); return 1; }
                    if (hit == 1 && host.arrowCursor != 0 && host.isPointerOverGuest?.Invoke() == false)
                    {
                        nint blank = host.getBlankCursorHandle?.Invoke() ?? 0;
                        nint handled = DefSubclassProc(hwnd, msg, wParam, lParam);
                        nint current = GetCursor();
                        if (current == 0 || current == blank) { SetCursor(host.arrowCursor); return 1; }
                        return handled;
                    }
                }
                if (uIdSubclass == SubclassId)
                {
                    if (msg == 0x0082) host.Dispose(); // WM_NCDESTROY
                    else if (msg is 0x001F or 0x0231 || (msg is 0x00A1 or 0x00A4 && IsCaption((int)wParam)))
                    {
                        host.Deactivate();
                        host.onNonClientInteraction?.Invoke();
                    }
                    else if (msg == 0x00A0 && IsCaption((int)wParam) && !host.active)
                        host.onNonClientHover?.Invoke();
                    else if (msg == WmActivate && ((uint)wParam & 0xffff) == 0) host.Deactivate();
                    else if (msg == WmInput && host.active) host.HandleRawInput(lParam);
                }
                else if (msg == 0x0082) host.childHwnds.Remove(hwnd);
            }
        }
        catch (Exception ex) { AppDiagnostics.FailureOnce("Console", "RelativeMouseCallbackFault", ex, TraceEventType.Warning); }
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    private static bool IsCaption(int hit) => hit is 2 or 8 or 9 or 20;

    private void Deactivate()
    {
        if (!active) return;
        SetActive(false);
        onDeactivated();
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
    private static partial int ScreenToClient(nint hwnd, Point* pt);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial nint LoadCursorW(nint instance, nint name);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial nint GetCursor();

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
