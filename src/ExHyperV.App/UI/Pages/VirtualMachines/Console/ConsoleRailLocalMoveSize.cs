namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal enum ConsoleRailMoveSizeMode : byte
{
    None = 0,
    Left = 1,
    Right = 2,
    Top = 3,
    TopLeft = 4,
    TopRight = 5,
    Bottom = 6,
    BottomLeft = 7,
    BottomRight = 8,
    Move = 9
}

internal readonly record struct ConsoleRailBounds(int Left, int Top, int Right, int Bottom)
{
    internal int Width => Right - Left;
    internal int Height => Bottom - Top;
    internal bool IsValid => Width > 0 && Height > 0;

    internal static ConsoleRailBounds FromSize(int x, int y, int width, int height) =>
        new(x, y, x + Math.Max(1, width), y + Math.Max(1, height));
}

/// <summary>
/// Tracks the invisible outer DWM frame border between Win32 GetWindowRect (consumed by
/// MS-RDPERP TS_RAIL_ORDER_WINDOWMOVE) and DWMWA_EXTENDED_FRAME_BOUNDS (reported by HiDef
/// RAIL WindowUpdate orders). Provides an accurate Windows 10/11 DPI prior and self-calibrates
/// per window from observed guest acknowledgements.
/// </summary>
internal readonly record struct ConsoleRailFrameInset(int Left, int Top, int Right, int Bottom)
{
    private const uint WsThickFrame = 0x00040000;
    private const uint WsSysMenu = 0x00080000;
    private const uint WsDlgFrame = 0x00400000;
    private const uint WsCaption = 0x00C00000;
    private const uint WsChild = 0x40000000;
    private const uint WsExToolWindow = 0x00000080;

    internal static ConsoleRailFrameInset Zero => new(0, 0, 0, 0);

    internal static ConsoleRailFrameInset EstimateForWindow(uint remoteStyle, uint remoteExStyle, uint dpi)
    {
        if ((remoteStyle & WsChild) != 0 || (remoteExStyle & WsExToolWindow) != 0)
            return Zero;
        if ((remoteStyle & (WsThickFrame | WsCaption | WsSysMenu | WsDlgFrame)) == 0)
            return Zero;

        // Windows 10/11 DWM invisible extended-frame inset matches
        // SM_CXSIZEFRAME(dpi) + SM_CXPADDEDBORDER(dpi) - visibleBorder(dpi) = 3 + round(4 * dpi / 96):
        // 7px @ 100%, 8px @ 125%, 9px @ 150%, 10px @ 175%, 11px @ 200%, 13px @ 250%, 15px @ 300%.
        double scale = Math.Max(96u, dpi) / 96.0;
        int side = Math.Clamp(3 + (int)Math.Round(4.0 * scale, MidpointRounding.AwayFromZero), 7, 18);
        return new ConsoleRailFrameInset(side, 0, side, side);
    }

    internal (short Left, short Top, short Right, short Bottom) InflateForMoveWindow(ConsoleRailBounds visible) =>
    (
        (short)Math.Clamp(visible.Left - Left, short.MinValue, short.MaxValue),
        (short)Math.Clamp(visible.Top - Top, short.MinValue, short.MaxValue),
        (short)Math.Clamp(visible.Right + Right, short.MinValue, short.MaxValue),
        (short)Math.Clamp(visible.Bottom + Bottom, short.MinValue, short.MaxValue)
    );

    internal static bool TryCalibrate(
        ConsoleRailBounds sentWireRect,
        ConsoleRailBounds guestVisibleRect,
        out ConsoleRailFrameInset calibrated)
    {
        calibrated = Zero;
        if (!sentWireRect.IsValid || !guestVisibleRect.IsValid)
            return false;

        int l = guestVisibleRect.Left - sentWireRect.Left;
        int t = guestVisibleRect.Top - sentWireRect.Top;
        int r = sentWireRect.Right - guestVisibleRect.Right;
        int b = sentWireRect.Bottom - guestVisibleRect.Bottom;

        // Require non-negative, bounded, horizontally symmetric insets so screen-edge or
        // WM_GETMINMAXINFO clamps cannot corrupt per-window frame calibration.
        if (l is < 0 or > 24 || t is < 0 or > 4 || r is < 0 or > 24 || b is < 0 or > 24)
            return false;
        if (Math.Abs(l - r) > 2 || Math.Abs(b - l) > 4)
            return false;

        calibrated = new ConsoleRailFrameInset(l, t, r, b);
        return true;
    }
}

internal static class ConsoleRailMoveSizeGeometry
{
    internal static ConsoleRailMoveSizeMode FromProtocolType(ushort moveSizeType) => moveSizeType switch
    {
        1 => ConsoleRailMoveSizeMode.Left,
        2 => ConsoleRailMoveSizeMode.Right,
        3 => ConsoleRailMoveSizeMode.Top,
        4 => ConsoleRailMoveSizeMode.TopLeft,
        5 => ConsoleRailMoveSizeMode.TopRight,
        6 => ConsoleRailMoveSizeMode.Bottom,
        7 => ConsoleRailMoveSizeMode.BottomLeft,
        8 => ConsoleRailMoveSizeMode.BottomRight,
        9 => ConsoleRailMoveSizeMode.Move,
        _ => ConsoleRailMoveSizeMode.None
    };

    internal static bool IsResize(ConsoleRailMoveSizeMode mode) =>
        mode is >= ConsoleRailMoveSizeMode.Left and <= ConsoleRailMoveSizeMode.BottomRight;

    internal static bool HasLeft(ConsoleRailMoveSizeMode mode) =>
        mode is ConsoleRailMoveSizeMode.Left or ConsoleRailMoveSizeMode.TopLeft or ConsoleRailMoveSizeMode.BottomLeft;

    internal static bool HasRight(ConsoleRailMoveSizeMode mode) =>
        mode is ConsoleRailMoveSizeMode.Right or ConsoleRailMoveSizeMode.TopRight or ConsoleRailMoveSizeMode.BottomRight;

    internal static bool HasTop(ConsoleRailMoveSizeMode mode) =>
        mode is ConsoleRailMoveSizeMode.Top or ConsoleRailMoveSizeMode.TopLeft or ConsoleRailMoveSizeMode.TopRight;

    internal static bool HasBottom(ConsoleRailMoveSizeMode mode) =>
        mode is ConsoleRailMoveSizeMode.Bottom or ConsoleRailMoveSizeMode.BottomLeft or ConsoleRailMoveSizeMode.BottomRight;

    internal static ConsoleRailMoveSizeMode HitTestHaloEdge(
        int cursorX, int cursorY, int winX, int winY, int winW, int winH, int cornerMargin)
    {
        if (winW <= 0 || winH <= 0) return ConsoleRailMoveSizeMode.None;
        int corner = Math.Max(8, cornerMargin);
        bool left = cursorX < winX;
        bool right = cursorX >= winX + winW;
        bool top = cursorY < winY;
        bool bottom = cursorY >= winY + winH;
        if (!left && !right && !top && !bottom)
            return ConsoleRailMoveSizeMode.None;

        bool nearLeft = left || cursorX < winX + corner;
        bool nearRight = right || cursorX >= winX + winW - corner;
        bool nearTop = top || cursorY < winY + corner;
        bool nearBottom = bottom || cursorY >= winY + winH - corner;

        if (nearLeft && nearTop) return ConsoleRailMoveSizeMode.TopLeft;
        if (nearRight && nearTop) return ConsoleRailMoveSizeMode.TopRight;
        if (nearLeft && nearBottom) return ConsoleRailMoveSizeMode.BottomLeft;
        if (nearRight && nearBottom) return ConsoleRailMoveSizeMode.BottomRight;
        if (left) return ConsoleRailMoveSizeMode.Left;
        if (right) return ConsoleRailMoveSizeMode.Right;
        if (top) return ConsoleRailMoveSizeMode.Top;
        if (bottom) return ConsoleRailMoveSizeMode.Bottom;
        return ConsoleRailMoveSizeMode.None;
    }

    internal static ConsoleRailBounds ComputeUpdatedBounds(
        ConsoleRailMoveSizeMode mode,
        ConsoleRailBounds origin,
        int dx,
        int dy,
        int minWidth,
        int minHeight,
        int desktopWidth,
        int desktopHeight)
    {
        int deskW = Math.Max(origin.Right, Math.Max(1, desktopWidth));
        int deskH = Math.Max(origin.Bottom, Math.Max(1, desktopHeight));

        if (mode == ConsoleRailMoveSizeMode.Move)
        {
            int w = Math.Max(1, origin.Width);
            int h = Math.Max(1, origin.Height);
            int keepVisibleX = Math.Min(80, w);
            int minX = Math.Min(origin.Left, keepVisibleX - w);
            int maxX = Math.Max(origin.Left, Math.Max(0, desktopWidth - keepVisibleX));
            int minY = Math.Min(0, origin.Top);
            int maxY = Math.Max(origin.Top, Math.Max(0, desktopHeight - Math.Min(40, h)));

            int nextX = Math.Clamp(origin.Left + dx, minX, maxX);
            int nextY = Math.Clamp(origin.Top + dy, minY, maxY);
            return ConsoleRailBounds.FromSize(nextX, nextY, w, h);
        }

        if (!IsResize(mode))
            return origin;

        int effMinW = Math.Clamp(minWidth, 64, Math.Max(64, origin.Width));
        int effMinH = Math.Clamp(minHeight, 64, Math.Max(64, origin.Height));

        int left = origin.Left;
        int top = origin.Top;
        int right = origin.Right;
        int bottom = origin.Bottom;

        if (HasLeft(mode))
        {
            int minLeft = Math.Min(0, origin.Left);
            int maxLeft = right - effMinW;
            left = Math.Clamp(origin.Left + dx, minLeft, maxLeft);
        }
        else if (HasRight(mode))
        {
            int minRight = left + effMinW;
            int maxRight = Math.Max(deskW, origin.Right);
            right = Math.Clamp(origin.Right + dx, minRight, maxRight);
        }

        if (HasTop(mode))
        {
            int minTop = Math.Min(0, origin.Top);
            int maxTop = bottom - effMinH;
            top = Math.Clamp(origin.Top + dy, minTop, maxTop);
        }
        else if (HasBottom(mode))
        {
            int minBottom = top + effMinH;
            int maxBottom = Math.Max(deskH, origin.Bottom);
            bottom = Math.Clamp(origin.Bottom + dy, minBottom, maxBottom);
        }

        return new ConsoleRailBounds(left, top, right, bottom);
    }
}

/// <summary>
/// Non-modal host-side move/resize controller for RAIL proxy windows. Moves run directly on the
/// proxy HWND at native host refresh rate; resizes track a lightweight host preview frame and
/// coalesce guest TS_RAIL_ORDER_WINDOWMOVE updates to pause-settle + release to eliminate
/// per-pixel guest NVENC encoder rebuild storms and Snap Strip popups.
/// </summary>
internal sealed class ConsoleRailLocalMoveSizeSession
{
    internal const int DefaultMinWidth = 180;
    internal const int DefaultMinHeight = 144;

    private bool active;
    private uint windowId;
    private ConsoleRailMoveSizeMode mode;
    private ConsoleRailBounds originBounds;
    private ConsoleRailBounds cancelRestoreBounds;
    private ConsoleRailBounds currentBounds;
    private ConsoleRailBounds lastCommittedBounds;
    private bool hasIntermediateCommit;
    private bool guestMovedBeforeTakeover;
    private int grabCursorX, grabCursorY;
    private int minWidth, minHeight;
    private int desktopWidth, desktopHeight;

    internal bool IsActive => active;
    internal uint WindowId => active ? windowId : 0u;
    internal ConsoleRailMoveSizeMode Mode => active ? mode : ConsoleRailMoveSizeMode.None;
    internal bool IsMove => active && mode == ConsoleRailMoveSizeMode.Move;
    internal bool IsResize => active && ConsoleRailMoveSizeGeometry.IsResize(mode);
    internal ConsoleRailBounds OriginBounds => originBounds;
    internal ConsoleRailBounds CurrentBounds => currentBounds;
    internal ConsoleRailBounds LastCommittedBounds => lastCommittedBounds;
    internal bool HasIntermediateCommit => active && hasIntermediateCommit;

    internal bool IsControlling(uint targetWindowId) => active && windowId == targetWindowId;
    internal bool IsMoving(uint targetWindowId) => active && windowId == targetWindowId && mode == ConsoleRailMoveSizeMode.Move;
    internal bool IsResizing(uint targetWindowId) => active && windowId == targetWindowId && ConsoleRailMoveSizeGeometry.IsResize(mode);

    internal void BeginMove(
        uint targetWindowId,
        ConsoleRailBounds origin,
        int cursorX,
        int cursorY,
        int desktopW,
        int desktopH,
        bool guestNudgedBeforeTakeover = true,
        ConsoleRailBounds? cancelBounds = null)
    {
        active = true;
        windowId = targetWindowId;
        mode = ConsoleRailMoveSizeMode.Move;
        originBounds = origin;
        cancelRestoreBounds = cancelBounds is { IsValid: true } restore ? restore : origin;
        currentBounds = origin;
        lastCommittedBounds = origin;
        hasIntermediateCommit = false;
        guestMovedBeforeTakeover = guestNudgedBeforeTakeover;
        grabCursorX = cursorX;
        grabCursorY = cursorY;
        minWidth = origin.Width;
        minHeight = origin.Height;
        desktopWidth = Math.Max(1, desktopW);
        desktopHeight = Math.Max(1, desktopH);
    }

    internal void BeginResize(
        uint targetWindowId,
        ConsoleRailMoveSizeMode resizeEdge,
        ConsoleRailBounds origin,
        int cursorX,
        int cursorY,
        int learnedMinWidth,
        int learnedMinHeight,
        int desktopW,
        int desktopH,
        bool guestNudgedBeforeTakeover = false,
        ConsoleRailBounds? cancelBounds = null)
    {
        if (!ConsoleRailMoveSizeGeometry.IsResize(resizeEdge))
            throw new ArgumentOutOfRangeException(nameof(resizeEdge));

        active = true;
        windowId = targetWindowId;
        mode = resizeEdge;
        originBounds = origin;
        cancelRestoreBounds = cancelBounds is { IsValid: true } restore ? restore : origin;
        currentBounds = origin;
        lastCommittedBounds = origin;
        hasIntermediateCommit = false;
        guestMovedBeforeTakeover = guestNudgedBeforeTakeover;
        grabCursorX = cursorX;
        grabCursorY = cursorY;
        minWidth = Math.Clamp(Math.Max(DefaultMinWidth, learnedMinWidth), 64, Math.Max(64, origin.Width));
        minHeight = Math.Clamp(Math.Max(DefaultMinHeight, learnedMinHeight), 64, Math.Max(64, origin.Height));
        desktopWidth = Math.Max(1, desktopW);
        desktopHeight = Math.Max(1, desktopH);
    }

    internal bool UpdateCursor(int cursorX, int cursorY, out ConsoleRailBounds updated)
    {
        if (!active)
        {
            updated = default;
            return false;
        }

        var next = ConsoleRailMoveSizeGeometry.ComputeUpdatedBounds(
            mode,
            originBounds,
            cursorX - grabCursorX,
            cursorY - grabCursorY,
            minWidth,
            minHeight,
            desktopWidth,
            desktopHeight);

        if (next == currentBounds)
        {
            updated = currentBounds;
            return false;
        }

        currentBounds = next;
        updated = next;
        return true;
    }

    internal bool TryTakePauseSettleTarget(out ConsoleRailBounds target)
    {
        if (!IsResize || currentBounds == lastCommittedBounds)
        {
            target = default;
            return false;
        }

        lastCommittedBounds = currentBounds;
        hasIntermediateCommit = true;
        target = currentBounds;
        return true;
    }

    internal bool TryCompleteCommit(
        out uint completedWindowId,
        out ConsoleRailMoveSizeMode completedMode,
        out ConsoleRailBounds finalBounds,
        out bool needsMoveWindow)
    {
        if (!active)
        {
            completedWindowId = 0;
            completedMode = ConsoleRailMoveSizeMode.None;
            finalBounds = default;
            needsMoveWindow = false;
            return false;
        }

        completedWindowId = windowId;
        completedMode = mode;
        finalBounds = currentBounds;
        needsMoveWindow = currentBounds != lastCommittedBounds || guestMovedBeforeTakeover;
        Reset();
        return true;
    }

    internal bool TryCancel(
        out uint canceledWindowId,
        out ConsoleRailMoveSizeMode canceledMode,
        out ConsoleRailBounds restoreBounds,
        out bool needsRestoreMoveWindow)
    {
        if (!active)
        {
            canceledWindowId = 0;
            canceledMode = ConsoleRailMoveSizeMode.None;
            restoreBounds = default;
            needsRestoreMoveWindow = false;
            return false;
        }

        canceledWindowId = windowId;
        canceledMode = mode;
        restoreBounds = cancelRestoreBounds;
        needsRestoreMoveWindow = hasIntermediateCommit || guestMovedBeforeTakeover || cancelRestoreBounds != originBounds;
        Reset();
        return true;
    }

    internal void Reset()
    {
        active = false;
        windowId = 0;
        mode = ConsoleRailMoveSizeMode.None;
        originBounds = default;
        cancelRestoreBounds = default;
        currentBounds = default;
        lastCommittedBounds = default;
        hasIntermediateCommit = false;
        guestMovedBeforeTakeover = false;
        grabCursorX = grabCursorY = 0;
        minWidth = minHeight = 0;
        desktopWidth = desktopHeight = 0;
    }
}

/// <summary>
/// Holds committed host geometry briefly after sending TS_RAIL_ORDER_WINDOWMOVE until the guest
/// confirms the matching WindowUpdate, preventing stale in-flight orders from snapping the window
/// back while self-calibrating DWM frame insets and minimum tracking dimensions.
/// </summary>
internal struct ConsoleRailGeometryGuard
{
    private const long DefaultGuardMs = 700;
    private const int MatchTolerancePx = 28;

    private bool active;
    private bool expectSizeChange;
    private long expiresAt;
    private ConsoleRailBounds targetVisible;
    private ConsoleRailBounds sentWire;

    internal bool IsActive(long nowTick) => active && nowTick < expiresAt;
    internal bool IsHoldingPosition(long nowTick) => active && nowTick < expiresAt;
    internal bool IsHoldingSize(long nowTick) => active && expectSizeChange && nowTick < expiresAt;
    internal ConsoleRailBounds TargetVisible => targetVisible;

    internal void Begin(
        ConsoleRailBounds targetVisibleBounds,
        ConsoleRailBounds sentWireBounds,
        bool expectResize,
        long nowTick,
        long guardMs = DefaultGuardMs)
    {
        active = true;
        expectSizeChange = expectResize;
        targetVisible = targetVisibleBounds;
        sentWire = sentWireBounds;
        expiresAt = nowTick + Math.Max(100, guardMs);
    }

    internal void Clear()
    {
        active = false;
        expectSizeChange = false;
        expiresAt = 0;
        targetVisible = default;
        sentWire = default;
    }

    internal bool OnGuestBounds(
        ConsoleRailBounds guestVisible,
        long nowTick,
        out ConsoleRailFrameInset? calibratedInset,
        out int? learnedMinWidth,
        out int? learnedMinHeight)
    {
        calibratedInset = null;
        learnedMinWidth = null;
        learnedMinHeight = null;

        if (!active) return false;
        if (nowTick >= expiresAt)
        {
            Clear();
            return false;
        }
        if (!guestVisible.IsValid)
            return false;

        bool posClose = Math.Abs(guestVisible.Left - targetVisible.Left) <= MatchTolerancePx
            && Math.Abs(guestVisible.Top - targetVisible.Top) <= MatchTolerancePx;
        bool farCornerClose = Math.Abs(guestVisible.Right - targetVisible.Right) <= MatchTolerancePx
            && Math.Abs(guestVisible.Bottom - targetVisible.Bottom) <= MatchTolerancePx;
        if (!posClose && !(expectSizeChange && farCornerClose))
            return false;

        bool sizeClose = Math.Abs(guestVisible.Width - targetVisible.Width) <= MatchTolerancePx
            && Math.Abs(guestVisible.Height - targetVisible.Height) <= MatchTolerancePx;

        if (posClose && sizeClose)
        {
            if (ConsoleRailFrameInset.TryCalibrate(sentWire, guestVisible, out var inset))
                calibratedInset = inset;
            Clear();
            return true;
        }

        if (expectSizeChange)
        {
            bool clampedW = guestVisible.Width > targetVisible.Width + 4;
            bool clampedH = guestVisible.Height > targetVisible.Height + 4;
            if (clampedW || clampedH)
            {
                if (clampedW) learnedMinWidth = guestVisible.Width;
                if (clampedH) learnedMinHeight = guestVisible.Height;
                Clear();
                return true;
            }
        }

        return false;
    }
}
