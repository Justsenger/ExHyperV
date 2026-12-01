using ExHyperV.Mcp.Localization;
using ExHyperV.Services;

namespace ExHyperV.Mcp.Console;

internal readonly record struct KeyChord(
    IReadOnlyList<ConsoleKeyEvent> Events,
    bool IsPause = false,
    bool IsCtrlAltDel = false);

internal static class ConsoleKeyMap
{
    public const int DefaultTypeBatchEvents = 16;

    private const ushort LeftShiftScanCode = 0x2A;
    private const ushort LeftCtrlScanCode = 0x1D;
    private const ushort LeftAltScanCode = 0x38;
    private const ushort DeleteScanCode = 0x53;

    private readonly record struct KeySpec(ushort ScanCode, bool Extended = false, bool Shift = false);

    private static readonly Dictionary<string, KeySpec> NamedKeys = BuildNamedKeys();
    private static readonly Dictionary<char, KeySpec> AsciiChars = BuildAsciiChars();

    public static KeyChord ParseChord(string expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
            throw new ArgumentException(L.Get("Key_EmptyExpression"));

        string trimmed = expression.Trim();
        if (trimmed == "+")
            return new([new(LeftShiftScanCode, false, true), new(0x0D, false, true), new(0x0D, false, false), new(LeftShiftScanCode, false, false)]);

        List<string> tokens = SplitTokens(trimmed);
        if (tokens.Count == 0)
            throw new ArgumentException(L.Format("Key_InvalidExpression", expression));

        if (tokens.Count == 1 && tokens[0].Equals("Pause", StringComparison.OrdinalIgnoreCase))
            return new([], IsPause: true);

        var specs = new List<KeySpec>(tokens.Count);
        foreach (string token in tokens)
        {
            if (token.Equals("Pause", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException(L.Get("Key_PauseCannotCombine"));
            if (!TryResolveToken(token, out KeySpec spec))
                throw new ArgumentException(L.Format("Key_UnsupportedToken", token));
            specs.Add(spec);
        }

        if (IsCtrlAltDeleteChord(specs))
            return new([], IsCtrlAltDel: true);

        bool alreadyHasShift = specs.Take(specs.Count - 1).Any(s => s.ScanCode is LeftShiftScanCode or 0x36);
        var pressed = new List<(ushort ScanCode, bool Extended)>(specs.Count + 1);
        for (int i = 0; i < specs.Count; i++)
        {
            KeySpec spec = specs[i];
            if (spec.Shift && !alreadyHasShift)
            {
                pressed.Add((LeftShiftScanCode, false));
                alreadyHasShift = true;
            }
            if (!pressed.Any(item => item.ScanCode == spec.ScanCode && item.Extended == spec.Extended))
                pressed.Add((spec.ScanCode, spec.Extended));
        }

        var events = new List<ConsoleKeyEvent>(pressed.Count * 2);
        foreach (var (code, ext) in pressed)
            events.Add(new ConsoleKeyEvent(code, ext, true));
        for (int i = pressed.Count - 1; i >= 0; i--)
            events.Add(new ConsoleKeyEvent(pressed[i].ScanCode, pressed[i].Extended, false));

        return new KeyChord(events);
    }

    public static bool IsPureAsciiTypeable(string text)
    {
        foreach (char c in text)
        {
            if (c is '\r' or '\n' or '\t') continue;
            if (!AsciiChars.ContainsKey(c)) return false;
        }
        return true;
    }

    /// <summary>
    /// Converts ASCII text into small paced scan-code batches while coalescing Shift across consecutive shifted characters.
    /// Small batches prevent overflowing the Hyper-V VMMS synthetic keyboard ring buffer in RdpBasic.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<ConsoleKeyEvent>> BuildAsciiBatches(string text, int maxEventsPerBatch = DefaultTypeBatchEvents)
    {
        if (maxEventsPerBatch is < 4 or > 128)
            throw new ArgumentOutOfRangeException(nameof(maxEventsPerBatch));

        var batches = new List<IReadOnlyList<ConsoleKeyEvent>>();
        var current = new List<ConsoleKeyEvent>(maxEventsPerBatch);
        bool shiftHeld = false;

        void FlushBatch()
        {
            if (shiftHeld)
            {
                current.Add(new ConsoleKeyEvent(LeftShiftScanCode, false, false));
                shiftHeld = false;
            }
            if (current.Count > 0)
            {
                batches.Add(current);
                current = new List<ConsoleKeyEvent>(maxEventsPerBatch);
            }
        }

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                c = '\n';
            }

            if (!AsciiChars.TryGetValue(c, out KeySpec spec))
                throw new ArgumentException(L.Format("Key_NonAsciiScancode", (int)c));

            // Compute exact events needed including Shift transitions and reserve 1 slot for closing Shift Up if Shift will remain held.
            int transition = spec.Shift != shiftHeld ? 1 : 0;
            int reserveClose = spec.Shift ? 1 : 0;
            if (current.Count + transition + 2 + reserveClose > maxEventsPerBatch)
                FlushBatch();

            if (spec.Shift && !shiftHeld)
            {
                current.Add(new ConsoleKeyEvent(LeftShiftScanCode, false, true));
                shiftHeld = true;
            }
            else if (!spec.Shift && shiftHeld)
            {
                current.Add(new ConsoleKeyEvent(LeftShiftScanCode, false, false));
                shiftHeld = false;
            }

            current.Add(new ConsoleKeyEvent(spec.ScanCode, spec.Extended, true));
            current.Add(new ConsoleKeyEvent(spec.ScanCode, spec.Extended, false));
        }

        FlushBatch();
        return batches;
    }

    public static IReadOnlyList<ConsoleKeyEvent> PasteShortcutEvents(string? pasteShortcut = null)
    {
        if (string.IsNullOrWhiteSpace(pasteShortcut))
        {
            return
            [
                new(LeftCtrlScanCode, false, true),
                new(0x2F, false, true),
                new(0x2F, false, false),
                new(LeftCtrlScanCode, false, false)
            ];
        }
        var chord = ParseChord(pasteShortcut);
        if (chord.IsPause || chord.IsCtrlAltDel || chord.Events.Count == 0)
            throw new ArgumentException(L.Format("Key_InvalidPasteShortcut", pasteShortcut));
        return chord.Events;
    }

    public static IReadOnlyList<ConsoleKeyEvent> BuildModifierEvents(IReadOnlyList<string>? modifiers, bool down)
    {
        if (modifiers is null || modifiers.Count == 0) return [];
        var list = new List<ConsoleKeyEvent>(modifiers.Count);
        foreach (string raw in modifiers)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string token = raw.Trim();
            if (!TryResolveToken(token, out KeySpec spec))
                throw new ArgumentException(L.Format("Key_UnsupportedModifier", token));
            list.Add(new ConsoleKeyEvent(spec.ScanCode, spec.Extended, down));
        }
        if (!down) list.Reverse();
        return list;
    }

    public static ConsoleKeyboardToggleState ParseToggleState(IReadOnlyList<string>? locks)
    {
        ConsoleKeyboardToggleState flags = ConsoleKeyboardToggleState.None;
        if (locks is null) return flags;
        foreach (string raw in locks)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string normalized = raw.Trim().ToLowerInvariant();
            flags |= normalized switch
            {
                "capslock" or "caps" => ConsoleKeyboardToggleState.CapsLock,
                "numlock" or "num" => ConsoleKeyboardToggleState.NumLock,
                "scrolllock" or "scroll" => ConsoleKeyboardToggleState.ScrollLock,
                "none" => ConsoleKeyboardToggleState.None,
                _ => throw new ArgumentException(L.Format("Key_UnsupportedLockName", raw))
            };
        }
        return flags;
    }

    private static List<string> SplitTokens(string expression)
    {
        var tokens = new List<string>();
        int start = 0;
        for (int i = 0; i < expression.Length; i++)
        {
            if (expression[i] != '+') continue;
            string part = expression[start..i].Trim();
            if (part.Length > 0) tokens.Add(part);
            if (i == expression.Length - 1)
            {
                tokens.Add("+");
                return tokens;
            }
            start = i + 1;
        }
        if (start < expression.Length)
        {
            string tail = expression[start..].Trim();
            if (tail.Length > 0) tokens.Add(tail);
        }
        return tokens;
    }

    private static bool TryResolveToken(string token, out KeySpec spec)
    {
        if (NamedKeys.TryGetValue(token, out spec)) return true;
        if (token.Length == 1 && AsciiChars.TryGetValue(token[0], out spec)) return true;
        spec = default;
        return false;
    }

    private static bool IsCtrlAltDeleteChord(List<KeySpec> specs)
    {
        if (specs.Count != 3) return false;
        bool hasCtrl = specs.Any(s => s.ScanCode == LeftCtrlScanCode);
        bool hasAlt = specs.Any(s => s.ScanCode == LeftAltScanCode);
        bool hasDel = specs.Any(s => s.ScanCode == DeleteScanCode && s.Extended);
        return hasCtrl && hasAlt && hasDel;
    }

    private static Dictionary<string, KeySpec> BuildNamedKeys()
    {
        var map = new Dictionary<string, KeySpec>(StringComparer.OrdinalIgnoreCase)
        {
            ["Esc"] = new(0x01),
            ["Escape"] = new(0x01),
            ["Backspace"] = new(0x0E),
            ["Back"] = new(0x0E),
            ["Tab"] = new(0x0F),
            ["Enter"] = new(0x1C),
            ["Return"] = new(0x1C),
            ["Space"] = new(0x39),
            ["Spacebar"] = new(0x39),
            ["CapsLock"] = new(0x3A),
            ["NumLock"] = new(0x45),
            ["ScrollLock"] = new(0x46),

            ["Ctrl"] = new(LeftCtrlScanCode),
            ["Control"] = new(LeftCtrlScanCode),
            ["LeftCtrl"] = new(LeftCtrlScanCode),
            ["LCtrl"] = new(LeftCtrlScanCode),
            ["RightCtrl"] = new(LeftCtrlScanCode, Extended: true),
            ["RCtrl"] = new(LeftCtrlScanCode, Extended: true),

            ["Shift"] = new(LeftShiftScanCode),
            ["LeftShift"] = new(LeftShiftScanCode),
            ["LShift"] = new(LeftShiftScanCode),
            ["RightShift"] = new(0x36),
            ["RShift"] = new(0x36),

            ["Alt"] = new(LeftAltScanCode),
            ["LeftAlt"] = new(LeftAltScanCode),
            ["LAlt"] = new(LeftAltScanCode),
            ["RightAlt"] = new(LeftAltScanCode, Extended: true),
            ["RAlt"] = new(LeftAltScanCode, Extended: true),
            ["AltGr"] = new(LeftAltScanCode, Extended: true),

            ["Win"] = new(0x5B, Extended: true),
            ["Windows"] = new(0x5B, Extended: true),
            ["Meta"] = new(0x5B, Extended: true),
            ["Super"] = new(0x5B, Extended: true),
            ["LeftWin"] = new(0x5B, Extended: true),
            ["LWin"] = new(0x5B, Extended: true),
            ["RightWin"] = new(0x5C, Extended: true),
            ["RWin"] = new(0x5C, Extended: true),
            ["Menu"] = new(0x5D, Extended: true),
            ["Apps"] = new(0x5D, Extended: true),
            ["ContextMenu"] = new(0x5D, Extended: true),

            ["Insert"] = new(0x52, Extended: true),
            ["Ins"] = new(0x52, Extended: true),
            ["Delete"] = new(DeleteScanCode, Extended: true),
            ["Del"] = new(DeleteScanCode, Extended: true),
            ["Home"] = new(0x47, Extended: true),
            ["End"] = new(0x4F, Extended: true),
            ["PageUp"] = new(0x49, Extended: true),
            ["PgUp"] = new(0x49, Extended: true),
            ["PageDown"] = new(0x51, Extended: true),
            ["PgDn"] = new(0x51, Extended: true),

            ["Up"] = new(0x48, Extended: true),
            ["ArrowUp"] = new(0x48, Extended: true),
            ["Down"] = new(0x50, Extended: true),
            ["ArrowDown"] = new(0x50, Extended: true),
            ["Left"] = new(0x4B, Extended: true),
            ["ArrowLeft"] = new(0x4B, Extended: true),
            ["Right"] = new(0x4D, Extended: true),
            ["ArrowRight"] = new(0x4D, Extended: true),
            ["PrintScreen"] = new(0x37, Extended: true),
            ["PrtSc"] = new(0x37, Extended: true),

            ["F1"] = new(0x3B), ["F2"] = new(0x3C), ["F3"] = new(0x3D), ["F4"] = new(0x3E),
            ["F5"] = new(0x3F), ["F6"] = new(0x40), ["F7"] = new(0x41), ["F8"] = new(0x42),
            ["F9"] = new(0x43), ["F10"] = new(0x44), ["F11"] = new(0x57), ["F12"] = new(0x58),

            ["Minus"] = new(0x0C),
            ["Equal"] = new(0x0D),
            ["Equals"] = new(0x0D),
            ["Plus"] = new(0x0D, Shift: true),
            ["BracketLeft"] = new(0x1A),
            ["BracketRight"] = new(0x1B),
            ["Backslash"] = new(0x2B),
            ["Semicolon"] = new(0x27),
            ["Quote"] = new(0x28),
            ["Apostrophe"] = new(0x28),
            ["Backquote"] = new(0x29),
            ["Grave"] = new(0x29),
            ["Comma"] = new(0x33),
            ["Period"] = new(0x34),
            ["Slash"] = new(0x35),

            ["NumPad0"] = new(0x52), ["NumPad1"] = new(0x4F), ["NumPad2"] = new(0x50), ["NumPad3"] = new(0x51),
            ["NumPad4"] = new(0x4B), ["NumPad5"] = new(0x4C), ["NumPad6"] = new(0x4D),
            ["NumPad7"] = new(0x47), ["NumPad8"] = new(0x48), ["NumPad9"] = new(0x49),
            ["NumPadMultiply"] = new(0x37), ["NumPadAdd"] = new(0x4E), ["NumPadSubtract"] = new(0x4A),
            ["NumPadDecimal"] = new(0x53), ["NumPadDivide"] = new(0x35, Extended: true), ["NumPadEnter"] = new(0x1C, Extended: true),
        };

        (string Name, ushort Code)[] letters =
        [
            ("Q", 0x10), ("W", 0x11), ("E", 0x12), ("R", 0x13), ("T", 0x14), ("Y", 0x15), ("U", 0x16), ("I", 0x17), ("O", 0x18), ("P", 0x19),
            ("A", 0x1E), ("S", 0x1F), ("D", 0x20), ("F", 0x21), ("G", 0x22), ("H", 0x23), ("J", 0x24), ("K", 0x25), ("L", 0x26),
            ("Z", 0x2C), ("X", 0x2D), ("C", 0x2E), ("V", 0x2F), ("B", 0x30), ("N", 0x31), ("M", 0x32),
            ("1", 0x02), ("2", 0x03), ("3", 0x04), ("4", 0x05), ("5", 0x06), ("6", 0x07), ("7", 0x08), ("8", 0x09), ("9", 0x0A), ("0", 0x0B)
        ];
        foreach (var (name, code) in letters) map[name] = new(code);
        return map;
    }

    private static Dictionary<char, KeySpec> BuildAsciiChars()
    {
        var map = new Dictionary<char, KeySpec>
        {
            ['\n'] = new(0x1C),
            ['\t'] = new(0x0F),
            [' '] = new(0x39),

            ['`'] = new(0x29), ['~'] = new(0x29, Shift: true),
            ['1'] = new(0x02), ['!'] = new(0x02, Shift: true),
            ['2'] = new(0x03), ['@'] = new(0x03, Shift: true),
            ['3'] = new(0x04), ['#'] = new(0x04, Shift: true),
            ['4'] = new(0x05), ['$'] = new(0x05, Shift: true),
            ['5'] = new(0x06), ['%'] = new(0x06, Shift: true),
            ['6'] = new(0x07), ['^'] = new(0x07, Shift: true),
            ['7'] = new(0x08), ['&'] = new(0x08, Shift: true),
            ['8'] = new(0x09), ['*'] = new(0x09, Shift: true),
            ['9'] = new(0x0A), ['('] = new(0x0A, Shift: true),
            ['0'] = new(0x0B), [')'] = new(0x0B, Shift: true),
            ['-'] = new(0x0C), ['_'] = new(0x0C, Shift: true),
            ['='] = new(0x0D), ['+'] = new(0x0D, Shift: true),

            ['['] = new(0x1A), ['{'] = new(0x1A, Shift: true),
            [']'] = new(0x1B), ['}'] = new(0x1B, Shift: true),
            ['\\'] = new(0x2B), ['|'] = new(0x2B, Shift: true),
            [';'] = new(0x27), [':'] = new(0x27, Shift: true),
            ['\''] = new(0x28), ['"'] = new(0x28, Shift: true),
            [','] = new(0x33), ['<'] = new(0x33, Shift: true),
            ['.'] = new(0x34), ['>'] = new(0x34, Shift: true),
            ['/'] = new(0x35), ['?'] = new(0x35, Shift: true),
        };

        (char Lower, ushort Code)[] letters =
        [
            ('q', 0x10), ('w', 0x11), ('e', 0x12), ('r', 0x13), ('t', 0x14), ('y', 0x15), ('u', 0x16), ('i', 0x17), ('o', 0x18), ('p', 0x19),
            ('a', 0x1E), ('s', 0x1F), ('d', 0x20), ('f', 0x21), ('g', 0x22), ('h', 0x23), ('j', 0x24), ('k', 0x25), ('l', 0x26),
            ('z', 0x2C), ('x', 0x2D), ('c', 0x2E), ('v', 0x2F), ('b', 0x30), ('n', 0x31), ('m', 0x32)
        ];
        foreach (var (lower, code) in letters)
        {
            map[lower] = new(code);
            map[char.ToUpperInvariant(lower)] = new(code, Shift: true);
        }
        return map;
    }
}
