using Nosedive.Core.Protocol;

namespace Nosedive.Core.Geometry;

/// <summary>
/// One monitor. <see cref="Bounds"/> are global physical pixels (Per-Monitor-V2 DPI aware process),
/// <see cref="DpiScale"/> is the monitor's scale factor (1.0 = 96 DPI, 1.5 = 144 DPI).
/// Display ids are 1-based; the primary monitor is 1.
/// </summary>
public sealed record DisplayInfo(uint Id, PhysicalRect Bounds, double DpiScale, bool IsPrimary, string? DeviceName = null)
{
    /// <summary>
    /// How <c>session.create</c> reports the display. The wire unit is physical pixels, so <c>scale</c> is 1;
    /// the brain only needs a consistent unit for points, frames and regions.
    /// </summary>
    public Display ToWire() => new(Id, Bounds.Width, Bounds.Height, 1, [Bounds.X, Bounds.Y]);
}

/// <summary>The monitor layout at one moment. Number displays with <see cref="Create"/>.</summary>
public sealed class DisplayLayout
{
    private DisplayLayout(IReadOnlyList<DisplayInfo> displays) => Displays = displays;

    public IReadOnlyList<DisplayInfo> Displays { get; }

    public DisplayInfo Primary => Displays[0];

    /// <summary>The bounding box of every monitor (the Windows "virtual screen").</summary>
    public PhysicalRect VirtualScreen => PhysicalRect.Union(Displays.Select(d => d.Bounds));

    /// <summary>
    /// Number monitors the way the protocol expects: the primary is 1, the rest follow
    /// left-to-right, then top-to-bottom, so ids are stable across enumeration order.
    /// </summary>
    public static DisplayLayout Create(IEnumerable<(PhysicalRect Bounds, double DpiScale, bool IsPrimary, string? Name)> monitors)
    {
        var list = monitors.ToList();
        if (list.Count == 0)
        {
            throw new ArgumentException("at least one monitor is required", nameof(monitors));
        }

        if (list.Count(m => m.IsPrimary) != 1)
        {
            // Odd driver states can report none or several: take the one containing (0,0), else the first.
            var origin = list.FindIndex(m => m.Bounds.Contains(0, 0));
            var primaryIndex = origin >= 0 ? origin : 0;
            list = [.. list.Select((m, i) => m with { IsPrimary = i == primaryIndex })];
        }

        var ordered = list.OrderByDescending(m => m.IsPrimary).ThenBy(m => m.Bounds.X).ThenBy(m => m.Bounds.Y).ToList();
        return new DisplayLayout([.. ordered.Select((m, i) => new DisplayInfo((uint)(i + 1), m.Bounds, m.DpiScale, m.IsPrimary, m.Name))]);
    }

    public DisplayInfo? ById(uint id) => Displays.FirstOrDefault(d => d.Id == id);

    /// <summary>The monitor containing a point, or the nearest one when the point is in a gap between monitors.</summary>
    public DisplayInfo At(PhysicalPoint p)
    {
        foreach (var d in Displays)
        {
            if (d.Bounds.Contains(p.X, p.Y))
            {
                return d;
            }
        }

        return Displays.MinBy(d => Distance(d.Bounds, p))!;
    }

    /// <summary>The monitor showing the largest part of a rectangle (a window), as Windows' MonitorFromRect does.</summary>
    public DisplayInfo Showing(PhysicalRect rect)
    {
        var best = Displays.MaxBy(d => d.Bounds.IntersectionArea(rect))!;
        return best.Bounds.IntersectionArea(rect) > 0 ? best : At(new PhysicalPoint(rect.X + (rect.Width / 2), rect.Y + (rect.Height / 2)));
    }

    private static double Distance(PhysicalRect r, PhysicalPoint p)
    {
        var dx = Math.Max(Math.Max(r.X - p.X, 0), p.X - (r.Right - 1));
        var dy = Math.Max(Math.Max(r.Y - p.Y, 0), p.Y - (r.Bottom - 1));
        return (dx * dx) + (dy * dy);
    }
}
