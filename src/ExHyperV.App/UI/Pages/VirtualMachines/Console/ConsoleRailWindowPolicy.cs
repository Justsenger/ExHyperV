using ExHyperV.App.Backend;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal static class ConsoleRailWindowPolicy
{
    private const uint Popup = 0x80000000, Caption = 0x00C00000, Child = 0x40000000, ThickFrame = 0x00040000;
    private const uint ClipChildren = 0x02000000, SysMenu = 0x00080000, MinimizeBox = 0x00020000;
    private const uint Topmost = 0x00000008, ToolWindow = 0x00000080, Layered = 0x00080000;
    private const uint Transparent = 0x00000020, AppWindow = 0x00040000, NoActivate = 0x08000000;
    private const uint SwHide = 0, SwShowMinimized = 2, SwShowMaximized = 3;

    // Top-level taskbar proxy windows need WS_SYSMENU | WS_MINIMIZEBOX so Windows Taskbar
    // click-to-minimize, Win+D, and the taskbar system menu work natively, while keeping
    // WS_CAPTION / WS_BORDER / WS_THICKFRAME unset preserves zero non-client frame area.
    internal static uint ComputeProxyWindowStyle(bool isPopup, bool hasStyleField, uint remoteStyle)
    {
        uint style = Popup | ClipChildren;
        if (!isPopup)
        {
            style |= SysMenu;
            if (!hasStyleField || (remoteStyle & MinimizeBox) != 0)
                style |= MinimizeBox;
        }
        return style;
    }

    // Win32 combo boxes can publish the drop-down list as a WS_CHILD with
    // its own topmost tool surface. Its shadow is a separate layered popup.
    internal static bool IsFloatingChild(uint style, uint extendedStyle) =>
        (style & Child) != 0 && (extendedStyle & (Topmost | ToolWindow)) == (Topmost | ToolWindow);

    // The guest snap strip arrives as a topmost layered popup. Its transparent
    // backdrop can be encoded as opaque black. Keep this shell UI off the host.
    // Tooltips and menus share the style, so require the desktop geometry too.
    internal static bool IsGuestSnapStrip(uint style, uint extendedStyle,
        int x, int y, int width, int height, int desktopWidth, int desktopHeight)
    {
        const uint required = Topmost | ToolWindow | Layered;
        return (style & (Popup | Caption | Child)) == Popup &&
               (extendedStyle & (required | AppWindow)) == required &&
               x == 0 && y == 0 && width == desktopWidth && width > 0 &&
               height > 0 && height <= desktopHeight / 2;
    }

    // Guest desktop-wide overlays (such as Magnifier's ScreenMagnifierWindow or Xbox Game Bar)
    // arrive as untitled, unowned, full-desktop topmost tool windows with layered/no-activate
    // overlay flags. Under DirectComposition they turn into invisible full-screen click blockers
    // over the host desktop, while real maximized/fullscreen apps carry titles and never set
    // WS_EX_TOOLWINDOW | WS_EX_TOPMOST overlay flags.
    internal static bool IsGuestFullscreenToolOverlay(
        uint ownerWindowId, uint style, uint extendedStyle, string? title,
        int x, int y, int width, int height, int desktopWidth, int desktopHeight)
    {
        if (ownerWindowId != 0) return false;
        if (!string.IsNullOrWhiteSpace(title)) return false;
        if ((style & (Caption | Child)) != 0) return false;
        if ((extendedStyle & (Topmost | ToolWindow | AppWindow)) != (Topmost | ToolWindow)) return false;
        if ((extendedStyle & (Layered | NoActivate | Transparent)) == 0) return false;
        return desktopWidth > 0 && desktopHeight > 0 &&
               x <= 0 && y <= 0 && width >= desktopWidth && height >= desktopHeight;
    }

    // HiDef RAIL crops each window surface to DWMWA_EXTENDED_FRAME_BOUNDS, omitting
    // Windows 10/11's ~7 DIP invisible outer resize border. Attach an invisible hollow
    // resize halo around resizable non-maximized top-level windows so grabbing edges
    // and corners feels identical to native host windows.
    internal static bool ShouldUseResizeHalo(
        uint ownerWindowId, uint style, uint extendedStyle, uint showState,
        int x, int y, int width, int height, int desktopWidth, int desktopHeight)
    {
        if (ownerWindowId != 0) return false;
        if (showState is SwHide or SwShowMinimized or SwShowMaximized) return false;
        if ((style & ThickFrame) == 0 || (style & Child) != 0) return false;
        if ((extendedStyle & (ToolWindow | NoActivate | Transparent)) != 0) return false;
        if (width <= 0 || height <= 0) return false;
        if (desktopWidth > 0 && desktopHeight > 0 &&
            x <= 0 && y <= 0 && width >= desktopWidth && height >= desktopHeight)
            return false;
        return true;
    }

    internal static (int Side, int Top) ComputeResizeHaloMargins(uint dpi)
    {
        double scale = Math.Max(96u, dpi) / 96.0;
        int side = Math.Clamp((int)Math.Round(7.0 * scale, MidpointRounding.AwayFromZero), 7, 16);
        int top = Math.Clamp((int)Math.Round(5.0 * scale, MidpointRounding.AwayFromZero), 5, 12);
        return (side, top);
    }

    // Windows 10/11 WS_THICKFRAME windows (both classic Win32 and UWP ApplicationFrameWindow)
    // place their ~7 DIP invisible resize border outside DWMWA_EXTENDED_FRAME_BOUNDS on the
    // left, right, and bottom edges (dL/dR/dB >= 7 px even at 96 DPI), while the top edge has
    // dT == 0 with its HTTOP strip starting at winY + 1. Clamping right/bottom inward to
    // (rightEdge - 1, bottomEdge - 1) or top to winY hits HTCLIENT on UWP ApplicationFrameWindow.
    // Keep left/right/bottom inside the real outer border and nudge top 1 px inside so all 8
    // edges and corners hit HTLEFT/HTRIGHT/HTTOP/HTBOTTOM identically across Win32 and UWP apps.
    internal static (int GuestX, int GuestY) MapHaloPointToGuest(
        int screenX, int screenY, int winX, int winY, int winW, int winH)
    {
        int w = Math.Max(1, winW);
        int h = Math.Max(1, winH);
        int rightEdge = winX + w;
        int bottomEdge = winY + h;

        int gx = screenX < winX
            ? Math.Max(winX - 4, screenX)
            : screenX >= rightEdge
                ? Math.Min(rightEdge + 3, screenX)
                : screenX;

        int gy = screenY < winY
            ? winY + Math.Min(1, h - 1)
            : screenY >= bottomEdge
                ? Math.Min(bottomEdge + 3, screenY)
                : screenY;

        return (gx, gy);
    }

    // During normal resize, keeping the GPU proxy HWND sized to the latest decoded surface
    // avoids briefly stretching an older swapchain. However, when a guest window unmaximizes
    // (or restores from fullscreen) and its app stalls before delivering a smaller surface,
    // keeping the stale fullscreen surface dimensions strands an oversized proxy HWND over the
    // host desktop and blocks input to host windows. Clamp back to the guest order bounds.
    internal static (int Width, int Height) ResolveGpuProxyWindowSize(
        uint showState, int orderW, int orderH, int surfaceW, int surfaceH, int desktopW, int desktopH)
    {
        if (showState != SwShowMaximized &&
            orderW > 0 && orderH > 0 &&
            desktopW > 0 && desktopH > 0 &&
            (surfaceW >= desktopW || surfaceH >= desktopH) &&
            (orderW < surfaceW || orderH < surfaceH))
        {
            return (orderW, orderH);
        }
        return (surfaceW, surfaceH);
    }

    internal static bool IsBlankBgra(byte[]? bgra)
    {
        if (bgra == null || bgra.Length < 4) return true;
        for (int i = 3; i < bgra.Length; i += 4)
            if (bgra[i] != 0) return false;
        return true;
    }

    internal static ConsoleGuestApp? TryMatchCatalogApp(string? windowTitle, IReadOnlyList<ConsoleGuestApp>? catalog)
    {
        if (string.IsNullOrWhiteSpace(windowTitle) || catalog is not { Count: > 0 })
            return null;

        string normalized = NormalizeWindowTitle(windowTitle);
        if (normalized.Length == 0) return null;

        // Pass 1: Exact match against localized guest app name (e.g. "设置", "录音机", "控制面板").
        foreach (var app in catalog)
        {
            if (string.Equals(normalized, NormalizeWindowTitle(app.Name), StringComparison.OrdinalIgnoreCase))
                return app;
        }

        // Pass 2: Standard Windows "<Document> - <AppName>" suffix match (e.g. "无标题 - 画图").
        string? suffix = ExtractTitleAppSuffix(normalized);
        if (suffix is { Length: >= 2 })
        {
            foreach (var app in catalog)
            {
                if (string.Equals(suffix, NormalizeWindowTitle(app.Name), StringComparison.OrdinalIgnoreCase))
                    return app;
            }
        }

        // Pass 3: Unique AUMID package token match when title language differs from catalog name
        // (e.g. "无标题 - Notepad" matching "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App").
        string tokenCandidate = suffix is { Length: >= 4 } ? suffix : normalized;
        if (tokenCandidate.Length >= 4)
        {
            ConsoleGuestApp? tokenMatch = null;
            foreach (var app in catalog)
            {
                if (!MatchesAppIdToken(app.Id, tokenCandidate)) continue;
                if (tokenMatch != null) return null; // Ambiguous
                tokenMatch = app;
            }
            if (tokenMatch != null) return tokenMatch;
        }

        return null;
    }

    private static string NormalizeWindowTitle(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        Span<char> buffer = raw.Length <= 256 ? stackalloc char[raw.Length] : new char[raw.Length];
        int len = 0;
        foreach (char c in raw)
        {
            if (c is '\u200B' or '\u200C' or '\u200D' or '\u200E' or '\u200F' or '\uFEFF')
                continue;
            buffer[len++] = c;
        }
        return new string(buffer[..len]).Trim();
    }

    private static string? ExtractTitleAppSuffix(string normalizedTitle)
    {
        int sep = -1;
        int sepLen = 0;
        ReadOnlySpan<string> separators = [" - ", " — ", " – "];
        foreach (string s in separators)
        {
            int idx = normalizedTitle.LastIndexOf(s, StringComparison.Ordinal);
            if (idx > sep) { sep = idx; sepLen = s.Length; }
        }
        if (sep < 0 || sep + sepLen >= normalizedTitle.Length) return null;
        string tail = normalizedTitle[(sep + sepLen)..].Trim();
        return tail.Length > 0 ? tail : null;
    }

    private static bool MatchesAppIdToken(string appId, string candidate)
    {
        if (string.IsNullOrWhiteSpace(appId) || candidate.Length < 4) return false;
        string clean = candidate.StartsWith("Microsoft ", StringComparison.OrdinalIgnoreCase)
            ? candidate[10..].Trim()
            : candidate;
        if (clean.Length < 4) return false;

        int bang = appId.IndexOf('!');
        string pkg = bang > 0 ? appId[..bang] : appId;
        int underscore = pkg.IndexOf('_');
        if (underscore > 0) pkg = pkg[..underscore];

        int dot = pkg.LastIndexOf('.');
        string segment = dot >= 0 && dot + 1 < pkg.Length ? pkg[(dot + 1)..] : pkg;
        if (string.Equals(segment, clean, StringComparison.OrdinalIgnoreCase))
            return true;
        if (segment.StartsWith("Windows", StringComparison.OrdinalIgnoreCase) &&
            segment.Length - 7 >= 4 &&
            string.Equals(segment[7..], clean, StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }
}

/// <summary>
/// Tracks pre-existing guest desktop windows reported when a RAIL session attaches
/// to an already signed-in guest session, minimizing and hiding them so only apps
/// explicitly launched from App Session appear on the host desktop.
/// </summary>
internal sealed class ConsoleRailInitialWindowFilter
{
    private const uint SwHide = 0, SwShowMinimized = 2;
    private const uint Child = 0x40000000, ToolWindow = 0x00000080, NoActivate = 0x08000000;

    private bool suppressing = true;
    private readonly HashSet<uint> suppressedIds = [];
    private readonly HashSet<uint> minimizeSentIds = [];
    private readonly HashSet<uint> pendingMinimizeIds = [];

    internal bool IsSuppressing => suppressing;
    internal int PendingSuppressedCount => suppressedIds.Count;
    internal int PendingMinimizeCount => pendingMinimizeIds.Count;

    internal void EndSuppression() => suppressing = false;

    /// <summary>
    /// Records a window ID whose RDPGFX surface arrived before its RAIL WindowCreate order
    /// while initial suppression is active. Keeping it in suppressedIds ensures a late-arriving
    /// WindowCreate for that pre-existing window is still minimized and hidden even if the
    /// suppression gate closes before the WindowCreate order arrives.
    /// </summary>
    internal void ObservePreExistingSurface(uint windowId)
    {
        if (suppressing && windowId != 0)
            suppressedIds.Add(windowId);
    }

    internal static bool IsSweepSettled(
        long nowTick,
        long loginCompletedTick,
        bool hasWindowCreateSnapshot,
        bool hasPendingMinimizes,
        long lastInitialSurfaceTick,
        long lastWindowCreateTick,
        long lastSuppressedActivityTick,
        long lastMinimizeSentTick)
    {
        const long quietAfterSnapshotMs = 150;
        const long minimizeWaitCapMs = 2000;
        const long surfaceSilenceFallbackMs = 1000;
        const long emptyDesktopFallbackMs = 1200;
        const long hardMaxAfterLoginMs = 10000;

        if (nowTick - loginCompletedTick >= hardMaxAfterLoginMs) return true;

        long lastActivity = Math.Max(lastInitialSurfaceTick, Math.Max(lastWindowCreateTick, lastSuppressedActivityTick));

        if (hasWindowCreateSnapshot)
        {
            if (hasPendingMinimizes && (lastMinimizeSentTick == 0 || (nowTick - lastMinimizeSentTick) < minimizeWaitCapMs))
                return false;
            return lastActivity == 0 || (nowTick - lastActivity) >= quietAfterSnapshotMs;
        }

        // In HiDef RAIL, RDPGFX WindowSurface frames for all pre-existing desktop windows
        // stream in before the RAIL WindowCreate batch. Never release suppression while
        // those initial surfaces are still actively arriving.
        if (lastInitialSurfaceTick != 0)
            return (nowTick - lastInitialSurfaceTick) >= surfaceSilenceFallbackMs;

        return (nowTick - loginCompletedTick) >= emptyDesktopFallbackMs;
    }

    internal void OnWindowDeleted(uint windowId)
    {
        suppressedIds.Remove(windowId);
        minimizeSentIds.Remove(windowId);
        pendingMinimizeIds.Remove(windowId);
    }

    internal static bool CanMinimizeTopLevel(uint ownerWindowId, uint style, uint extendedStyle, int width, int height) =>
        ownerWindowId == 0 && width > 0 && height > 0 &&
        (style & Child) == 0 && (extendedStyle & (ToolWindow | NoActivate)) == 0;

    internal (bool Suppress, bool SendMinimize) Evaluate(
        uint windowId, uint showState, uint ownerWindowId, uint style, uint extendedStyle, int width, int height)
    {
        if (showState is SwHide or SwShowMinimized)
        {
            // Once the guest confirms the window is minimized or hidden, release suppression
            // so launching that single-instance app later restores it onto the host cleanly.
            suppressedIds.Remove(windowId);
            pendingMinimizeIds.Remove(windowId);
            return (false, false);
        }

        if (suppressing || suppressedIds.Contains(windowId))
        {
            suppressedIds.Add(windowId);
            bool sendMinimize = CanMinimizeTopLevel(ownerWindowId, style, extendedStyle, width, height)
                && minimizeSentIds.Add(windowId);
            if (sendMinimize) pendingMinimizeIds.Add(windowId);
            return (true, sendMinimize);
        }

        return (false, false);
    }
}

/// <summary>
/// Tracks an in-flight host-initiated minimize or restore (from Taskbar click, Alt+Tab, or Win+D)
/// until the guest confirms the matching RAIL ShowState, preventing stale in-flight orders or
/// surfaces from bouncing the host proxy window back and causing a visible flash.
/// </summary>
internal struct ConsoleRailHostShowTransition
{
    private const long DefaultGuardMs = 1500;
    private const uint SwShowMinimized = 2;

    private byte pending; // 0 = none, 1 = minimizing, 2 = restoring
    private long expiresAt;

    internal bool IsMinimizing(long nowTick) => pending == 1 && nowTick < expiresAt;
    internal bool IsRestoring(long nowTick) => pending == 2 && nowTick < expiresAt;

    internal void BeginMinimize(long nowTick)
    {
        pending = 1;
        expiresAt = nowTick + DefaultGuardMs;
    }

    internal void BeginRestore(long nowTick)
    {
        pending = 2;
        expiresAt = nowTick + DefaultGuardMs;
    }

    internal void Clear()
    {
        pending = 0;
        expiresAt = 0;
    }

    internal void OnGuestShowState(uint showState)
    {
        if (showState == 0) Clear();
        else if (pending == 1 && showState == SwShowMinimized) Clear();
        else if (pending == 2 && showState != SwShowMinimized) Clear();
    }
}
