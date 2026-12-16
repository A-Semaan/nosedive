using Nosedive.Core.Geometry;

namespace Nosedive.Core.Commands;

/// <summary>
/// What the agent holds down after events it posted (drive mode): keys pressed and not
/// released (<c>hold control</c>) and mouse buttons. A stop (Esc twice, takeover, a failed
/// post, exit) lets go of all of it, so the agent never leaves a key down.
/// </summary>
public sealed class HeldInput
{
    private readonly List<string> _keys = [];
    private readonly List<MouseButton> _buttons = [];
    private PhysicalPoint? _pointer;
    private PhysicalPoint? _pressedAt;

    public bool IsEmpty => _keys.Count == 0 && _buttons.Count == 0;

    public IReadOnlyList<string> Keys => _keys;

    /// <summary><c>hold mouse right</c> parses to the key <c>mouse_right</c>: that button.</summary>
    public static MouseButton? MouseButtonOf(string key) => key switch
    {
        "mouse_left" => MouseButton.Left,
        "mouse_right" => MouseButton.Right,
        "mouse_middle" => MouseButton.Middle,
        _ => null,
    };

    public static string NameOf(MouseButton b) => "mouse_" + b.ToString().ToLowerInvariant();

    /// <summary>Record one event that went out (all its OS records were accepted).</summary>
    public void Apply(PlannedEvent e)
    {
        switch (e)
        {
            case KeyDownEvent k when !_keys.Contains(k.Key):
                _keys.Add(k.Key);
                break;
            case KeyUpEvent k:
                _keys.Remove(k.Key);
                break;
            case MouseMoveEvent m:
                _pointer = m.To;
                break;
            case MouseDownEvent d when !_buttons.Contains(d.Button):
                if (_buttons.Count == 0)
                {
                    _pressedAt = _pointer;
                }

                _buttons.Add(d.Button);
                break;
            case MouseUpEvent u:
                _buttons.Remove(u.Button);
                if (_buttons.Count == 0)
                {
                    _pressedAt = null;
                }

                break;
        }
    }

    /// <summary>Names for <c>computer.input.nack.released</c> and <c>client.state.held</c>: keys, then mouse buttons.</summary>
    public IReadOnlyList<string> Names() => [.. _keys, .. _buttons.Select(NameOf)];

    /// <summary>Let go of everything where the pointer is: buttons up first, then keys in reverse order (<c>release all</c>).</summary>
    public IReadOnlyList<PlannedEvent> ReleaseEvents() =>
        [.. _buttons.Select(b => (PlannedEvent)new MouseUpEvent(b)), .. Enumerable.Reverse(_keys).Select(k => (PlannedEvent)new KeyUpEvent(k))];

    /// <summary>
    /// What a stop lets go with: a held button first goes back to where it went down
    /// (a button fires where it is released), then everything goes up.
    /// </summary>
    public IReadOnlyList<PlannedEvent> LetGoEvents()
    {
        var back = _pressedAt is { } p && _buttons.Count > 0 ? new PlannedEvent[] { new MouseMoveEvent(p) } : [];
        return [.. back, .. ReleaseEvents()];
    }

    public void Clear()
    {
        _keys.Clear();
        _buttons.Clear();
        _pressedAt = null;
    }
}
