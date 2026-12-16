using System.Globalization;
using Nosedive.Core.Geometry;

namespace Nosedive.Core.Commands;

/// <summary>An OS-neutral input event. Dry-run reports these as <c>observed.planned</c>; drive mode posts them.</summary>
public abstract record PlannedEvent
{
    public abstract string Describe();

    public override string ToString() => Describe();
}

public sealed record MouseMoveEvent(PhysicalPoint To) : PlannedEvent
{
    public override string Describe() => string.Create(CultureInfo.InvariantCulture, $"mouse_move {To.X:0.0} {To.Y:0.0}");
}

public sealed record MouseDownEvent(MouseButton Button) : PlannedEvent
{
    public override string Describe() => $"mouse_down {Button.ToString().ToLowerInvariant()}";
}

public sealed record MouseUpEvent(MouseButton Button) : PlannedEvent
{
    public override string Describe() => $"mouse_up {Button.ToString().ToLowerInvariant()}";
}

/// <summary>Scroll by notches (positive dy scrolls down, positive dx scrolls right, as the brain plans).</summary>
public sealed record ScrollEvent(long Dx, long Dy) : PlannedEvent
{
    public override string Describe() => string.Create(CultureInfo.InvariantCulture, $"scroll {Dx} {Dy}");
}

public sealed record KeyDownEvent(string Key) : PlannedEvent
{
    public override string Describe() => $"key_down {Key}";
}

public sealed record KeyUpEvent(string Key) : PlannedEvent
{
    public override string Describe() => $"key_up {Key}";
}

/// <summary>Text typed as Unicode (no clipboard, no layout dependence).</summary>
public sealed record UnicodeTextEvent(string Text) : PlannedEvent
{
    public override string Describe() => string.Create(CultureInfo.InvariantCulture, $"unicode {Text.EnumerateRunes().Count()} chars");
}

public sealed record SleepEvent(int Milliseconds) : PlannedEvent
{
    public override string Describe() => string.Create(CultureInfo.InvariantCulture, $"sleep {Milliseconds}");
}
