using System.Runtime.InteropServices;
using global::Windows.Win32;
using global::Windows.Win32.UI.Input.KeyboardAndMouse;
using Nosedive.Core.Commands;
using Nosedive.Core.Geometry;
using Nosedive.Core.Protocol;
using Nosedive.Core.Safety;
using Nosedive.Core.Session;
using Nosedive.Windows.Interop;

namespace Nosedive.Windows.Input;

/// <summary>
/// Posts input with SendInput (drive mode, and background mode's fallback). Every record is
/// tagged with <see cref="InputArbiter.EventTag"/> so the hooks ignore it. Refuses to act when
/// the target is elevated, when the user holds a modifier, or off the bound target's window.
/// Never called in dry-run or guide: the session doesn't reach it there.
/// </summary>
internal sealed class SendInputSink : IInputSink
{
    private const int TypingPauseMs = 15; // per character: Windows 11 Notepad drops bursts
    private readonly HeldInput _held = new();
    private readonly object _gate = new();

    public string Name => "sendinput";

    public IReadOnlyList<string> Held
    {
        get
        {
            lock (_gate)
            {
                return _held.Names();
            }
        }
    }

    public async Task<string> PostAsync(IReadOnlyList<PlannedEvent> events, SessionMode mode, TargetApp? target, CancellationToken ct)
    {
        var layout = Displays.Layout();
        GuardTarget(events, target);
        foreach (var e in events)
        {
            ct.ThrowIfCancellationRequested();
            switch (e)
            {
                case SleepEvent s:
                    await Task.Delay(s.Milliseconds, ct).ConfigureAwait(false);
                    continue;
                case UnicodeTextEvent t:
                    await TypeAsync(t.Text, target, ct).ConfigureAwait(false);
                    continue;
                default:
                    Send([.. ToInputs(e, layout)]);
                    lock (_gate)
                    {
                        _held.Apply(e);
                    }

                    break;
            }
        }

        return ObservedVia.HidEvents;
    }

    public IReadOnlyList<string> LetGo() => Release(back: true);

    public IReadOnlyList<string> ReleaseAll() => Release(back: false);

    public PhysicalPoint PointerPosition() =>
        PInvoke.GetCursorPos(out var p) ? new PhysicalPoint(p.X, p.Y) : new PhysicalPoint(0, 0);

    private IReadOnlyList<string> Release(bool back)
    {
        IReadOnlyList<PlannedEvent> events;
        IReadOnlyList<string> names;
        lock (_gate)
        {
            names = _held.Names();
            events = back ? _held.LetGoEvents() : _held.ReleaseEvents();
            _held.Clear();
        }

        if (events.Count > 0)
        {
            var layout = Displays.Layout();
            Send([.. events.SelectMany(e => ToInputs(e, layout))]);
        }

        return names;
    }

    private static void GuardTarget(IReadOnlyList<PlannedEvent> events, TargetApp? target)
    {
        var foreground = Win32Windows.ForegroundProcessId();
        if (Win32Windows.IsElevated(foreground))
        {
            throw new InputRefusedException("off_target_window", "off_target_window: the window in front runs as administrator; Windows doesn't let Nosedive control it. Click a normal window first.");
        }

        if (UserHoldsModifier())
        {
            throw new InputRefusedException("bad_command", "bad_command: you are holding Shift, Ctrl, Alt or Win; let go and try again");
        }

        if (target is null)
        {
            return;
        }

        foreach (var m in events.OfType<MouseMoveEvent>())
        {
            var pid = Win32Windows.ProcessAt(m.To);
            if (pid != target.ProcessId)
            {
                throw new InputRefusedException(ClientErrors.OffTargetWindow, Win32Windows.IsElevated(pid)
                    ? "off_target_window: that point is on a window running as administrator, which Nosedive can't control"
                    : ClientErrors.OffTargetWindow);
            }
        }

        if (events.Any(e => e is KeyDownEvent or UnicodeTextEvent) && foreground != target.ProcessId)
        {
            throw new InputRefusedException(ClientErrors.OffTargetWindow, "off_target_window: keys go only to the target app while it is in front");
        }
    }

    private static bool UserHoldsModifier() =>
        new ushort[] { 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x5B, 0x5C }.Any(vk => (PInvoke.GetAsyncKeyState(vk) & 0x8000) != 0);

    private async Task TypeAsync(string text, TargetApp? target, CancellationToken ct)
    {
        var first = true;
        var units = new char[2];
        foreach (var rune in text.EnumerateRunes())
        {
            ct.ThrowIfCancellationRequested();
            if (!first)
            {
                await Task.Delay(TypingPauseMs, ct).ConfigureAwait(false);
                if (target is not null && Win32Windows.ForegroundProcessId() != target.ProcessId)
                {
                    throw new InputRefusedException(ClientErrors.OffTargetWindow, "off_target_window: another window came to the front while typing");
                }
            }

            first = false;
            var n = rune.EncodeToUtf16(units);
            var inputs = new List<INPUT>();
            for (var i = 0; i < n; i++)
            {
                if (units[i] == '\n')
                {
                    inputs.AddRange(Key(0x0D, down: true));
                    inputs.AddRange(Key(0x0D, down: false));
                    continue;
                }

                inputs.Add(Unicode(units[i], down: true));
                inputs.Add(Unicode(units[i], down: false));
            }

            Send([.. inputs]);
        }
    }

    private static IEnumerable<INPUT> ToInputs(PlannedEvent e, DisplayLayout layout) => e switch
    {
        MouseMoveEvent m => [Mouse(MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_ABSOLUTE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_VIRTUALDESK, m.To, layout, 0)],
        MouseDownEvent d => [Mouse(d.Button switch { MouseButton.Right => MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTDOWN, MouseButton.Middle => MOUSE_EVENT_FLAGS.MOUSEEVENTF_MIDDLEDOWN, _ => MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTDOWN }, null, layout, 0)],
        MouseUpEvent u => [Mouse(u.Button switch { MouseButton.Right => MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTUP, MouseButton.Middle => MOUSE_EVENT_FLAGS.MOUSEEVENTF_MIDDLEUP, _ => MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTUP }, null, layout, 0)],
        ScrollEvent s => [
            .. s.Dy != 0 ? new[] { Mouse(MOUSE_EVENT_FLAGS.MOUSEEVENTF_WHEEL, null, layout, (int)(-s.Dy * 120)) } : [],
            .. s.Dx != 0 ? new[] { Mouse(MOUSE_EVENT_FLAGS.MOUSEEVENTF_HWHEEL, null, layout, (int)(s.Dx * 120)) } : []],
        KeyDownEvent k => Key(Vk(k.Key), down: true),
        KeyUpEvent k => Key(Vk(k.Key), down: false),
        _ => [],
    };

    private static ushort Vk(string key)
    {
        if (KeyNames.TryGetVirtualKey(key, out var vk))
        {
            return vk;
        }

        if (key.Length == 1)
        {
            // Punctuation on the user's own layout.
            var scan = PInvoke.VkKeyScanEx(key[0], PInvoke.GetKeyboardLayout(0));
            if (scan != -1)
            {
                return (ushort)(scan & 0xFF);
            }
        }

        throw new InputRefusedException("bad_command", $"bad_command: unknown key {key}");
    }

    private static INPUT Mouse(MOUSE_EVENT_FLAGS flags, PhysicalPoint? to, DisplayLayout layout, int data)
    {
        var (dx, dy) = to is { } p ? CoordinateMapper.PhysicalToSendInputAbsolute(layout.VirtualScreen, p) : (0, 0);
        return new INPUT
        {
            type = INPUT_TYPE.INPUT_MOUSE,
            Anonymous = new INPUT._Anonymous_e__Union
            {
                mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = unchecked((uint)data), dwFlags = flags, dwExtraInfo = (nuint)InputArbiter.EventTag },
            },
        };
    }

    private static INPUT[] Key(ushort vk, bool down)
    {
        var flags = down ? 0 : KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP;
        if (KeyNames.IsExtended(vk))
        {
            flags |= KEYBD_EVENT_FLAGS.KEYEVENTF_EXTENDEDKEY;
        }

        return
        [
            new INPUT
            {
                type = INPUT_TYPE.INPUT_KEYBOARD,
                Anonymous = new INPUT._Anonymous_e__Union { ki = new KEYBDINPUT { wVk = (VIRTUAL_KEY)vk, dwFlags = flags, dwExtraInfo = (nuint)InputArbiter.EventTag } },
            },
        ];
    }

    private static INPUT Unicode(char c, bool down) => new()
    {
        type = INPUT_TYPE.INPUT_KEYBOARD,
        Anonymous = new INPUT._Anonymous_e__Union
        {
            ki = new KEYBDINPUT { wScan = c, dwFlags = KEYBD_EVENT_FLAGS.KEYEVENTF_UNICODE | (down ? 0 : KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP), dwExtraInfo = (nuint)InputArbiter.EventTag },
        },
    };

    private static unsafe void Send(INPUT[] inputs)
    {
        if (inputs.Length == 0)
        {
            return;
        }

        var sent = PInvoke.SendInput(inputs, sizeof(INPUT));
        if (sent != inputs.Length)
        {
            // UIPI blocks input into elevated windows without an error code worth showing.
            throw new InputRefusedException(ClientErrors.OffTargetWindow, $"off_target_window: Windows accepted {sent} of {inputs.Length} input events (an elevated window may be in front)");
        }
    }
}
