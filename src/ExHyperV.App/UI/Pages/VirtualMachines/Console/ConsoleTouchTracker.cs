namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal enum ConsoleTouchMoveAction
{
    Ignore,
    StartLeftDrag,
    ContinueLeftDrag
}

internal enum ConsoleTouchEndKind
{
    None,
    EmitLeftClick,
    ReleaseLeftDrag,
    CompleteRightHold,
    Cancel
}

internal readonly record struct ConsoleTouchEndResult(ConsoleTouchEndKind Kind, ushort X, ushort Y);

internal sealed class ConsoleTouchTracker(double dragThresholdDip = ConsoleTouchTracker.DefaultDragThresholdDip)
{
    internal const double DefaultDragThresholdDip = 10.0;
    internal const int DefaultHoldDelayMs = 550;

    private enum Phase
    {
        Idle,
        Pending,
        DraggingLeft,
        RightClicked
    }

    private readonly double dragThresholdSq = dragThresholdDip * dragThresholdDip;
    private Phase phase = Phase.Idle;
    private uint? pointerId;
    private double startDipX, startDipY;
    private ushort startX, startY, lastX, lastY;

    internal bool IsActive => phase != Phase.Idle;
    internal uint? ActivePointerId => pointerId;
    internal ushort StartX => startX;
    internal ushort StartY => startY;

    internal bool ShouldConsumePointer(uint id) => phase != Phase.Idle && pointerId == id;
    internal bool IsOtherTouchBlocked(uint id) => phase != Phase.Idle && pointerId != id;

    internal bool Begin(uint id, double dipX, double dipY, ushort guestX, ushort guestY)
    {
        if (phase != Phase.Idle) return false;
        pointerId = id;
        phase = Phase.Pending;
        startDipX = dipX;
        startDipY = dipY;
        startX = lastX = guestX;
        startY = lastY = guestY;
        return true;
    }

    internal ConsoleTouchMoveAction Move(uint id, double dipX, double dipY, ushort guestX, ushort guestY)
    {
        if (phase == Phase.Idle || pointerId != id) return ConsoleTouchMoveAction.Ignore;
        if (phase == Phase.RightClicked) return ConsoleTouchMoveAction.Ignore;
        if (phase == Phase.DraggingLeft)
        {
            lastX = guestX;
            lastY = guestY;
            return ConsoleTouchMoveAction.ContinueLeftDrag;
        }

        double dx = dipX - startDipX;
        double dy = dipY - startDipY;
        if (dx * dx + dy * dy <= dragThresholdSq) return ConsoleTouchMoveAction.Ignore;

        phase = Phase.DraggingLeft;
        lastX = guestX;
        lastY = guestY;
        return ConsoleTouchMoveAction.StartLeftDrag;
    }

    internal bool TryTriggerHold(out ushort guestX, out ushort guestY)
    {
        if (phase != Phase.Pending)
        {
            guestX = guestY = 0;
            return false;
        }
        phase = Phase.RightClicked;
        guestX = lastX = startX;
        guestY = lastY = startY;
        return true;
    }

    internal ConsoleTouchEndResult End(uint id, ushort? guestX, ushort? guestY, bool canceled)
    {
        if (phase == Phase.Idle || pointerId != id) return new(ConsoleTouchEndKind.None, 0, 0);
        Phase current = phase;
        ushort sx = startX, sy = startY;
        ushort rx = guestX ?? lastX, ry = guestY ?? lastY;
        Reset();

        if (canceled)
        {
            return current == Phase.DraggingLeft
                ? new(ConsoleTouchEndKind.ReleaseLeftDrag, rx, ry)
                : new(ConsoleTouchEndKind.Cancel, sx, sy);
        }

        return current switch
        {
            Phase.Pending => new(ConsoleTouchEndKind.EmitLeftClick, sx, sy),
            Phase.DraggingLeft => new(ConsoleTouchEndKind.ReleaseLeftDrag, rx, ry),
            Phase.RightClicked => new(ConsoleTouchEndKind.CompleteRightHold, sx, sy),
            _ => new(ConsoleTouchEndKind.None, 0, 0)
        };
    }

    internal void Reset()
    {
        phase = Phase.Idle;
        pointerId = null;
    }
}
