using ExHyperV.App.Backend;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal static class ConsoleRailWindowPolicy
{
    private const uint Popup = 0x80000000, Caption = 0x00C00000, Child = 0x40000000, ThickFrame = 0x00040000;
    private const uint Topmost = 0x00000008, ToolWindow = 0x00000080, Layered = 0x00080000;
    private const uint Transparent = 0x00000020, AppWindow = 0x00040000, NoActivate = 0x08000000;
    private const uint SwHide = 0, SwShowMinimized = 2, SwShowMaximized = 3;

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

    internal static (int GuestX, int GuestY) MapHaloPointToGuest(
        int screenX, int screenY, int winX, int winY, int winW, int winH)
    {
        int maxX = winX + Math.Max(1, winW) - 1;
        int maxY = winY + Math.Max(1, winH) - 1;
        return (Math.Clamp(screenX, winX, maxX), Math.Clamp(screenY, winY, maxY));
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
