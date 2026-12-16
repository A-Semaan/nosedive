namespace Nosedive.Core.Geometry;

/// <summary>A rectangle in global physical pixels (the virtual desktop; origins may be negative).</summary>
public readonly record struct PhysicalRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;

    public bool Contains(double x, double y) => x >= X && y >= Y && x < Right && y < Bottom;

    public double IntersectionArea(PhysicalRect other)
    {
        var w = Math.Min(Right, other.Right) - Math.Max(X, other.X);
        var h = Math.Min(Bottom, other.Bottom) - Math.Max(Y, other.Y);
        return w > 0 && h > 0 ? w * h : 0;
    }

    public static PhysicalRect Union(IEnumerable<PhysicalRect> rects)
    {
        var list = rects.ToList();
        if (list.Count == 0)
        {
            return default;
        }

        var left = list.Min(r => r.X);
        var top = list.Min(r => r.Y);
        return new PhysicalRect(left, top, list.Max(r => r.Right) - left, list.Max(r => r.Bottom) - top);
    }

    public double[] ToArray() => [X, Y, Width, Height];
}

/// <summary>A point in global physical pixels.</summary>
public readonly record struct PhysicalPoint(double X, double Y);

/// <summary>A point in a monitor's device-independent units (WPF DIPs), relative to that monitor's top-left.</summary>
public readonly record struct MonitorDipPoint(uint DisplayId, double X, double Y);
