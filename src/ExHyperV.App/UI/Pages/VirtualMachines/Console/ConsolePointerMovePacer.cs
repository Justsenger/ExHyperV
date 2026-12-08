using System.Diagnostics;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal enum ConsolePointerMoveAction
{
    Drop,
    SendNow,
    Defer
}

// Coalesces high-polling-rate (500-8000 Hz) absolute pointer movement streams into a
// steady cadence (default 125 Hz / 8 ms) with leading-edge immediacy and a trailing flush
// so interactive window drags stay smooth over RDP/VMBus without dropping the final pixel.
internal sealed class ConsolePointerMovePacer
{
    internal static readonly TimeSpan DefaultMinInterval = TimeSpan.FromMilliseconds(8);

    private readonly long frequency;
    private readonly long minIntervalTicks;
    private bool hasLastSent;
    private ushort lastSentX, lastSentY;
    private long lastSentTicks;
    private bool hasPending;
    private ushort pendingX, pendingY;

    internal ConsolePointerMovePacer(TimeSpan? minInterval = null, long? timestampFrequency = null)
    {
        frequency = timestampFrequency is > 0 ? timestampFrequency.Value : Stopwatch.Frequency;
        TimeSpan interval = minInterval ?? DefaultMinInterval;
        if (interval < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(minInterval));
        minIntervalTicks = interval == TimeSpan.Zero
            ? 0
            : Math.Max(1L, (long)Math.Round(interval.TotalSeconds * frequency));
    }

    internal bool HasPending => hasPending;

    internal ConsolePointerMoveAction Submit(ushort x, ushort y, long nowTicks, out ushort sendX, out ushort sendY)
    {
        sendX = 0;
        sendY = 0;

        bool elapsed = !hasLastSent || minIntervalTicks == 0 || (nowTicks - lastSentTicks) >= minIntervalTicks;
        if (elapsed)
        {
            hasPending = false;
            if (hasLastSent && x == lastSentX && y == lastSentY)
                return ConsolePointerMoveAction.Drop;

            hasLastSent = true;
            lastSentX = x;
            lastSentY = y;
            lastSentTicks = nowTicks;
            sendX = x;
            sendY = y;
            return ConsolePointerMoveAction.SendNow;
        }

        if (hasLastSent && x == lastSentX && y == lastSentY)
        {
            hasPending = false;
            return ConsolePointerMoveAction.Drop;
        }

        hasPending = true;
        pendingX = x;
        pendingY = y;
        return ConsolePointerMoveAction.Defer;
    }

    internal bool TryFlush(long nowTicks, out ushort sendX, out ushort sendY)
    {
        if (!hasPending)
        {
            sendX = 0;
            sendY = 0;
            return false;
        }

        ushort x = pendingX, y = pendingY;
        hasPending = false;
        if (hasLastSent && x == lastSentX && y == lastSentY)
        {
            sendX = 0;
            sendY = 0;
            return false;
        }

        hasLastSent = true;
        lastSentX = x;
        lastSentY = y;
        lastSentTicks = nowTicks;
        sendX = x;
        sendY = y;
        return true;
    }

    // Call immediately before sending a discrete button or wheel event at (eventX, eventY).
    // If a throttled movement was pending, emits one final move to (eventX, eventY) so
    // drag operations settle on the exact click/release pixel before the button transition.
    internal bool TryFlushForDiscreteEvent(ushort eventX, ushort eventY, long nowTicks, out ushort sendX, out ushort sendY)
    {
        bool hadPending = hasPending;
        hasPending = false;

        bool movedSinceLastSend = !hasLastSent || eventX != lastSentX || eventY != lastSentY;
        hasLastSent = true;
        lastSentX = eventX;
        lastSentY = eventY;
        lastSentTicks = nowTicks;

        if (hadPending && movedSinceLastSend)
        {
            sendX = eventX;
            sendY = eventY;
            return true;
        }

        sendX = 0;
        sendY = 0;
        return false;
    }

    internal void NoteSent(ushort x, ushort y, long nowTicks)
    {
        hasPending = false;
        hasLastSent = true;
        lastSentX = x;
        lastSentY = y;
        lastSentTicks = nowTicks;
    }

    internal TimeSpan RemainingDelay(long nowTicks)
    {
        if (!hasLastSent || minIntervalTicks == 0)
            return TimeSpan.FromMilliseconds(1);

        long remainingTicks = (lastSentTicks + minIntervalTicks) - nowTicks;
        if (remainingTicks <= 0)
            return TimeSpan.FromMilliseconds(1);

        double remainingMs = remainingTicks * 1000.0 / frequency;
        return TimeSpan.FromMilliseconds(Math.Clamp(Math.Ceiling(remainingMs), 1.0, 1000.0));
    }

    internal void Reset()
    {
        hasLastSent = false;
        hasPending = false;
        lastSentX = 0;
        lastSentY = 0;
        lastSentTicks = 0;
        pendingX = 0;
        pendingY = 0;
    }
}

// Accumulates high-polling-rate raw relative mouse deltas (dx, dy) into a bounded cadence
// (default 250 Hz / 4 ms) with zero count loss so 3D/FPS mouse look remains responsive
// without saturating the RDP input channel on 1000-8000 Hz mice.
internal sealed class ConsoleRelativePointerPacer
{
    internal static readonly TimeSpan DefaultMinInterval = TimeSpan.FromMilliseconds(4);

    private readonly long frequency;
    private readonly long minIntervalTicks;
    private bool hasLastSent;
    private long lastSentTicks;
    private long pendingDx, pendingDy;

    internal ConsoleRelativePointerPacer(TimeSpan? minInterval = null, long? timestampFrequency = null)
    {
        frequency = timestampFrequency is > 0 ? timestampFrequency.Value : Stopwatch.Frequency;
        TimeSpan interval = minInterval ?? DefaultMinInterval;
        if (interval < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(minInterval));
        minIntervalTicks = interval == TimeSpan.Zero
            ? 0
            : Math.Max(1L, (long)Math.Round(interval.TotalSeconds * frequency));
    }

    internal bool HasPending => pendingDx != 0 || pendingDy != 0;

    internal ConsolePointerMoveAction Submit(int dx, int dy, long nowTicks, out short sendDx, out short sendDy)
    {
        sendDx = 0;
        sendDy = 0;
        if (dx == 0 && dy == 0)
            return ConsolePointerMoveAction.Drop;

        long totalDx = pendingDx + dx;
        long totalDy = pendingDy + dy;
        bool overflow = totalDx < short.MinValue || totalDx > short.MaxValue ||
                        totalDy < short.MinValue || totalDy > short.MaxValue;
        bool elapsed = !hasLastSent || minIntervalTicks == 0 || (nowTicks - lastSentTicks) >= minIntervalTicks;

        if (elapsed || overflow)
        {
            if (totalDx == 0 && totalDy == 0)
            {
                pendingDx = 0;
                pendingDy = 0;
                return ConsolePointerMoveAction.Drop;
            }

            sendDx = (short)Math.Clamp(totalDx, short.MinValue, short.MaxValue);
            sendDy = (short)Math.Clamp(totalDy, short.MinValue, short.MaxValue);
            pendingDx = totalDx - sendDx;
            pendingDy = totalDy - sendDy;
            hasLastSent = true;
            lastSentTicks = nowTicks;
            return ConsolePointerMoveAction.SendNow;
        }

        pendingDx = totalDx;
        pendingDy = totalDy;
        return HasPending ? ConsolePointerMoveAction.Defer : ConsolePointerMoveAction.Drop;
    }

    internal bool TryFlush(long nowTicks, out short sendDx, out short sendDy)
    {
        if (!HasPending)
        {
            sendDx = 0;
            sendDy = 0;
            return false;
        }

        sendDx = (short)Math.Clamp(pendingDx, short.MinValue, short.MaxValue);
        sendDy = (short)Math.Clamp(pendingDy, short.MinValue, short.MaxValue);
        pendingDx -= sendDx;
        pendingDy -= sendDy;
        hasLastSent = true;
        lastSentTicks = nowTicks;
        return true;
    }

    internal TimeSpan RemainingDelay(long nowTicks)
    {
        if (!hasLastSent || minIntervalTicks == 0)
            return TimeSpan.FromMilliseconds(1);

        long remainingTicks = (lastSentTicks + minIntervalTicks) - nowTicks;
        if (remainingTicks <= 0)
            return TimeSpan.FromMilliseconds(1);

        double remainingMs = remainingTicks * 1000.0 / frequency;
        return TimeSpan.FromMilliseconds(Math.Clamp(Math.Ceiling(remainingMs), 1.0, 1000.0));
    }

    internal void Reset()
    {
        hasLastSent = false;
        lastSentTicks = 0;
        pendingDx = 0;
        pendingDy = 0;
    }
}
