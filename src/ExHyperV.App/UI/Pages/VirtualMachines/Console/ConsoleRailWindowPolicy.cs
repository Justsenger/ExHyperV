namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal static class ConsoleRailWindowPolicy
{
    private const uint Popup = 0x80000000, Caption = 0x00C00000, Child = 0x40000000;
    private const uint Topmost = 0x00000008, ToolWindow = 0x00000080, Layered = 0x00080000;
    private const uint AppWindow = 0x00040000;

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
        const long quietAfterSnapshotMs = 300;
        const long minimizeWaitCapMs = 2000;
        const long surfaceSilenceFallbackMs = 2000;
        const long emptyDesktopFallbackMs = 2500;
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
