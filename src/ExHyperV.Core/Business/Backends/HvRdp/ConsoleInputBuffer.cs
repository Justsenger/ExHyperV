using System.Buffers.Binary;

namespace ExHyperV.Services;

internal delegate bool ConsoleInputSender(uint kind, ReadOnlySpan<byte> payload);

// Called under the connection gate. Normal input takes the direct path; only a
// rejected release or an explicitly accepted sequence occupies this bounded buffer.
internal sealed class ConsoleInputBuffer(ConsoleInputSender send)
{
    internal const int MaxSequenceLength = 128;
    internal const int MaxHeadRetries = 8;
    private int headRetries;
    private readonly Queue<Command> pending = new();
    private readonly HashSet<int> pressed = new();
    private ushort pointerX, pointerY;
    internal int Width, Height;
    internal bool HasPending => pending.Count != 0;

    private readonly record struct Command(uint Kind, ushort Code, bool Extended, bool Down,
        ushort X = 0, ushort Y = 0, short Wheel = 0, short HorizontalWheel = 0)
    {
        internal int Identity => Kind == 1 ? Code + (Extended ? 256 : 0)
            : Kind is 2 or 10 && Code != 0 ? 512 + Code
            : Kind == 9 && Code != 0 ? 1024 + Code : 0;
        internal bool IsRelease => Identity != 0 && !Down;
    }

    internal bool Key(ushort code, bool extended, bool down)
        => code is > 0 and <= 255 && Submit(new(1, code, extended, down));

    internal bool UnicodeKey(ushort code, bool down)
        => code != 0 && Submit(new(9, code, false, down));

    internal bool Pointer(ushort x, ushort y, ConsolePointerButton button, bool down, short wheel, short horizontalWheel = 0)
    {
        if (button is not (ConsolePointerButton.None or ConsolePointerButton.Left or ConsolePointerButton.Right or ConsolePointerButton.Middle
            or ConsolePointerButton.XButton1 or ConsolePointerButton.XButton2)
            || wheel is < -255 or > 255 || horizontalWheel is < -255 or > 255 || (wheel != 0 && horizontalWheel != 0)
            || ((horizontalWheel != 0 || wheel != 0) && button != ConsolePointerButton.None)
            || (down && button == ConsolePointerButton.None) || Width <= 0 || Height <= 0) return false;
        bool release = button != ConsolePointerButton.None && !down;
        if (!release && (x >= Width || y >= Height)) return false;
        return Submit(new(2, (ushort)button, false, down, x, y, wheel, horizontalWheel));
    }

    internal bool RelativePointer(short dx, short dy, ConsolePointerButton button, bool down, short wheel, short horizontalWheel = 0)
    {
        if (button is not (ConsolePointerButton.None or ConsolePointerButton.Left or ConsolePointerButton.Right or ConsolePointerButton.Middle
            or ConsolePointerButton.XButton1 or ConsolePointerButton.XButton2)
            || wheel is < -255 or > 255 || horizontalWheel is < -255 or > 255 || (wheel != 0 && horizontalWheel != 0)
            || ((horizontalWheel != 0 || wheel != 0) && button != ConsolePointerButton.None)
            || (down && button == ConsolePointerButton.None) || Width <= 0 || Height <= 0) return false;
        return Submit(new(10, (ushort)button, false, down, unchecked((ushort)dx), unchecked((ushort)dy), wheel, horizontalWheel));
    }

    private bool Submit(Command command)
    {
        Flush();
        if (command.IsRelease && !pressed.Contains(command.Identity) &&
            !pending.Any(item => item.Down && item.Identity == command.Identity)) return false;
        if (pending.Count == 0 && TrySend(command)) return true;
        if (!command.IsRelease) return false;
        // At most one trailing release per key/button, in addition to a sequence
        // of at most 128 events: callers cannot grow the retry buffer without bound.
        Command? last = null;
        foreach (var item in pending) if (item.Identity == command.Identity) last = item;
        if (last is not { IsRelease: true }) pending.Enqueue(command);
        return true;
    }

    internal bool Keys(IReadOnlyList<ConsoleKeyEvent> events)
    {
        if (events.Count is 0 or > MaxSequenceLength) return false;
        var copy = events.ToArray();
        if (copy.Length is 0 or > MaxSequenceLength || copy.Any(e => e.ScanCode is 0 or > 255)) return false;
        Flush();
        if (HasPending) return false;
        foreach (var e in copy) pending.Enqueue(new(1, e.ScanCode, e.Extended, e.Down));
        Flush();
        return true;
    }

    internal bool Click(ushort x, ushort y, ConsolePointerButton button)
    {
        if (button is not (ConsolePointerButton.Left or ConsolePointerButton.Right or ConsolePointerButton.Middle
            or ConsolePointerButton.XButton1 or ConsolePointerButton.XButton2)
            || x >= Width || y >= Height) return false;
        Flush();
        if (HasPending) return false;
        pending.Enqueue(new(2, (ushort)button, false, true, x, y));
        pending.Enqueue(new(2, (ushort)button, false, false, x, y));
        Flush();
        return true;
    }

    private readonly HashSet<int> relativeButtons = [];

    internal void ReleaseAll()
    {
        // Explicit focus loss ends the gesture; discard its not-yet-sent presses.
        pending.Clear();
        headRetries = 0;
        foreach (int id in pressed.Order())
            pending.Enqueue(id >= 1024 ? new(9, (ushort)(id - 1024), false, false)
                : relativeButtons.Contains(id) ? new(10, (ushort)(id - 512), false, false)
                : id > 512 ? new(2, (ushort)(id - 512), false, false, pointerX, pointerY)
                : new(1, (ushort)(id & 255), id > 255, false));
        Flush();
    }

    internal void Flush()
    {
        while (pending.TryPeek(out var next))
        {
            if (!TrySend(next))
            {
                if (++headRetries < MaxHeadRetries) return;
                pressed.Remove(next.Identity);
                relativeButtons.Remove(next.Identity);
            }
            pending.Dequeue();
            headRetries = 0;
        }
    }

    internal void Clear() { headRetries = 0; pending.Clear(); pressed.Clear(); relativeButtons.Clear(); }

    // Preserve the existing eight-byte payload and down bit. Byte five carries extension flags.
    private static void WriteButtonAndWheel(Span<byte> data, Command command)
    {
        data[4] = (byte)((command.Code & 7) | (command.Down ? 8 : 0));
        data[5] = (byte)((command.Code >> 3) | (command.HorizontalWheel != 0 ? 0x80 : 0));
        BinaryPrimitives.WriteInt16LittleEndian(data[6..], command.HorizontalWheel != 0 ? command.HorizontalWheel : command.Wheel);
    }

    private bool TrySend(Command command)
    {
        Span<byte> data = stackalloc byte[8];
        int length;
        if (command.Kind == 1)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data, command.Code);
            data[2] = command.Extended ? (byte)1 : (byte)0;
            data[3] = command.Down ? (byte)1 : (byte)0;
            length = 4;
        }
        else if (command.Kind == 9)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data, command.Code);
            data[2] = command.Down ? (byte)1 : (byte)0;
            data[3] = 0;
            length = 4;
        }
        else if (command.Kind == 10)
        {
            if (Width <= 0 || Height <= 0) return false;
            BinaryPrimitives.WriteInt16LittleEndian(data, unchecked((short)command.X));
            BinaryPrimitives.WriteInt16LittleEndian(data[2..], unchecked((short)command.Y));
            WriteButtonAndWheel(data, command);
            length = 8;
        }
        else
        {
            if (Width <= 0 || Height <= 0) return false;
            // A resize must not prevent releasing a button at the previous position.
            ushort x = (ushort)Math.Min(command.X, Width - 1), y = (ushort)Math.Min(command.Y, Height - 1);
            BinaryPrimitives.WriteUInt16LittleEndian(data, x);
            BinaryPrimitives.WriteUInt16LittleEndian(data[2..], y);
            WriteButtonAndWheel(data, command);
            length = 8;
        }
        if (!send(command.Kind, data[..length])) return false;
        if (command.Kind == 2) { pointerX = command.X; pointerY = command.Y; }
        if (command.Identity != 0)
        {
            if (command.Kind == 10 && command.Down) relativeButtons.Add(command.Identity);
            else relativeButtons.Remove(command.Identity);
            if (command.Down) pressed.Add(command.Identity);
            else pressed.Remove(command.Identity);
        }
        return true;
    }
}
