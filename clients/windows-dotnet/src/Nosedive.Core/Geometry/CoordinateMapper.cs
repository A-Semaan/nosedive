namespace Nosedive.Core.Geometry;

/// <summary>
/// The one place where coordinates change units. Every conversion between
/// frame pixels (what the model sees), global physical pixels (what Windows reports to a
/// Per-Monitor-V2 aware process), per-monitor DIPs (what a WPF window on that monitor
/// draws in) and SendInput's normalized absolute units goes through here.
/// </summary>
public static class CoordinateMapper
{
    /// <summary>
    /// A frame pixel to the global physical point at that pixel's centre.
    /// Throws when the pixel is outside the frame (the brain must not act off-frame).
    /// </summary>
    public static PhysicalPoint FrameToPhysical(FrameMapping map, long px, long py)
    {
        if (!map.ContainsPixel(px, py))
        {
            throw new CoordinateException("bad_command: point outside the frame");
        }

        var sx = map.Region.Width / map.Width;
        var sy = map.Region.Height / map.Height;
        return new PhysicalPoint(map.Region.X + ((px + 0.5) * sx), map.Region.Y + ((py + 0.5) * sy));
    }

    /// <summary>A global physical rectangle (an element's bounds) to frame pixels, rounded outwards to whole pixels.</summary>
    public static (int X, int Y, int W, int H) PhysicalToFrameRect(FrameMapping map, PhysicalRect rect)
    {
        var sx = map.Width / map.Region.Width;
        var sy = map.Height / map.Region.Height;
        var x0 = (int)Math.Floor((rect.X - map.Region.X) * sx);
        var y0 = (int)Math.Floor((rect.Y - map.Region.Y) * sy);
        var x1 = (int)Math.Ceiling((rect.Right - map.Region.X) * sx);
        var y1 = (int)Math.Ceiling((rect.Bottom - map.Region.Y) * sy);
        return (x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>A global physical point to a frame pixel, or null when it isn't in the frame.</summary>
    public static (int X, int Y)? PhysicalToFrame(FrameMapping map, PhysicalPoint p)
    {
        var x = (int)Math.Floor((p.X - map.Region.X) * map.Width / map.Region.Width);
        var y = (int)Math.Floor((p.Y - map.Region.Y) * map.Height / map.Region.Height);
        return map.ContainsPixel(x, y) ? (x, y) : null;
    }

    /// <summary>
    /// A global physical point to DIPs relative to the top-left of the monitor showing it.
    /// A WPF window placed on that monitor (PMv2) draws at these coordinates.
    /// </summary>
    public static MonitorDipPoint PhysicalToMonitorDip(DisplayLayout layout, PhysicalPoint p)
    {
        var d = layout.At(p);
        return new MonitorDipPoint(d.Id, (p.X - d.Bounds.X) / d.DpiScale, (p.Y - d.Bounds.Y) / d.DpiScale);
    }

    /// <summary>The inverse of <see cref="PhysicalToMonitorDip"/>.</summary>
    public static PhysicalPoint MonitorDipToPhysical(DisplayLayout layout, MonitorDipPoint p)
    {
        var d = layout.ById(p.DisplayId) ?? throw new CoordinateException($"unknown display {p.DisplayId}");
        return new PhysicalPoint(d.Bounds.X + (p.X * d.DpiScale), d.Bounds.Y + (p.Y * d.DpiScale));
    }

    /// <summary>A monitor's size in its own DIPs (how big its WPF overlay window is).</summary>
    public static (double Width, double Height) MonitorSizeInDips(DisplayInfo d) =>
        (d.Bounds.Width / d.DpiScale, d.Bounds.Height / d.DpiScale);

    /// <summary>
    /// A global physical point to SendInput's absolute coordinates with
    /// MOUSEEVENTF_VIRTUALDESK: 0..65535 across the virtual screen.
    /// </summary>
    public static (int Dx, int Dy) PhysicalToSendInputAbsolute(PhysicalRect virtualScreen, PhysicalPoint p)
    {
        if (!virtualScreen.Contains(p.X, p.Y))
        {
            throw new CoordinateException("point outside the virtual screen");
        }

        // Windows maps an absolute value v to pixel floor(v * (size) / 65536) from the left edge;
        // aim at the pixel centre so rounding never lands on a neighbour.
        var px = Math.Floor(p.X) - virtualScreen.X;
        var py = Math.Floor(p.Y) - virtualScreen.Y;
        var dx = (int)Math.Round(((px + 0.5) * 65536.0) / virtualScreen.Width);
        var dy = (int)Math.Round(((py + 0.5) * 65536.0) / virtualScreen.Height);
        return (Math.Clamp(dx, 0, 65535), Math.Clamp(dy, 0, 65535));
    }

    /// <summary>The inverse of <see cref="PhysicalToSendInputAbsolute"/>: the pixel Windows will land on.</summary>
    public static PhysicalPoint SendInputAbsoluteToPhysical(PhysicalRect virtualScreen, int dx, int dy) =>
        new(virtualScreen.X + Math.Floor(dx * virtualScreen.Width / 65536.0),
            virtualScreen.Y + Math.Floor(dy * virtualScreen.Height / 65536.0));
}

public sealed class CoordinateException(string message) : Exception(message);
