using Nosedive.Core.Geometry;

namespace Nosedive.Core.Commands;

/// <summary>Turns a parsed pixel line into input events in global physical pixels. Element lines go through UI Automation instead.</summary>
public static class EventPlanner
{
    public static IReadOnlyList<PlannedEvent> Plan(ParsedLine line, FrameMapping map)
    {
        PlannedEvent At(long x, long y) => new MouseMoveEvent(CoordinateMapper.FrameToPhysical(map, x, y));
        static IEnumerable<PlannedEvent> Clicks(MouseButton b, int n) =>
            Enumerable.Range(0, n).SelectMany(_ => new PlannedEvent[] { new MouseDownEvent(b), new MouseUpEvent(b) });

        return line switch
        {
            MoveLine m => [At(m.X, m.Y)],
            ClickLine c => [At(c.X, c.Y), .. Clicks(c.Button, c.Count)],
            DoubleClickLine d => [At(d.X, d.Y), .. Clicks(MouseButton.Left, 2)],
            DragLine d => [At(d.X1, d.Y1), new MouseDownEvent(MouseButton.Left), At(d.X2, d.Y2), new MouseUpEvent(MouseButton.Left)],
            ScrollLine s => [At(s.X, s.Y), new ScrollEvent(s.Dx, s.Dy)],
            TypeLine t => [new UnicodeTextEvent(t.Text)],
            PressLine p => [.. p.Keys.Select(k => (PlannedEvent)new KeyDownEvent(k)), .. p.Keys.Reverse().Select(k => (PlannedEvent)new KeyUpEvent(k))],
            HoldLine h when HeldInput.MouseButtonOf(h.Key) is { } b => [new MouseDownEvent(b)],
            HoldLine h => [new KeyDownEvent(h.Key)],
            ReleaseLine r when HeldInput.MouseButtonOf(r.Key) is { } b => [new MouseUpEvent(b)],
            ReleaseLine r => [new KeyUpEvent(r.Key)],
            WaitLine w => [new SleepEvent(w.Milliseconds)],
            _ => throw new CommandParseException($"bad_command: {line.GetType().Name} has no input events"),
        };
    }
}
