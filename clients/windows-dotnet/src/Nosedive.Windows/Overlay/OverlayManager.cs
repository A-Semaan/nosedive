using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Nosedive.Core.Commands;
using Nosedive.Core.Geometry;
using Nosedive.Core.Protocol;
using Nosedive.Core.Session;
using Nosedive.Windows.Interop;

namespace Nosedive.Windows.Overlay;

/// <summary>
/// The on-screen companion: one overlay per monitor. Shows where the agent will act (and, in
/// dry-run, where it *would* have acted, with a DRY RUN tag), the capture border, and a status pill.
/// Every point goes through <see cref="CoordinateMapper"/>.
/// </summary>
internal sealed class OverlayManager : IDisposable
{
    private static readonly Brush DryRunBrush = Frozen(Color.FromRgb(0x4C, 0xC2, 0xFF));
    private static readonly Brush LiveBrush = Frozen(Color.FromRgb(0xFF, 0x7A, 0x45));
    private static readonly Brush BorderBrush = Frozen(Color.FromArgb(0xC0, 0xFF, 0x7A, 0x45));
    private static readonly TimeSpan MarkerTtl = TimeSpan.FromSeconds(2.5);
    private readonly List<OverlayWindow> _windows = [];
    private DisplayLayout? _layout;
    private TextBlock? _status;

    public void Show()
    {
        Rebuild();
    }

    /// <summary>Recreate the overlays when monitors change (connect, disconnect, DPI change).</summary>
    public void Rebuild()
    {
        foreach (var w in _windows)
        {
            w.Close();
        }

        _windows.Clear();
        _layout = Displays.Layout();
        foreach (var d in _layout.Displays)
        {
            var w = new OverlayWindow(d);
            w.Show();
            _windows.Add(w);
        }

        _status = new TextBlock { Foreground = Brushes.White, FontSize = 13, Padding = new Thickness(10, 4, 10, 4), Background = Frozen(Color.FromArgb(0xD0, 0x14, 0x18, 0x26)) };
        Canvas.SetRight(_status, 16);
        Canvas.SetTop(_status, 12);
        Primary?.Canvas.Children.Add(_status);
    }

    public void SetStatus(string text)
    {
        if (_status is not null)
        {
            _status.Text = text;
        }
    }

    /// <summary>A frame around what is being shared, so it is always clear what the model can see.</summary>
    public void ShowCaptureBorder(PhysicalRect? region)
    {
        foreach (var w in _windows)
        {
            foreach (var old in w.Canvas.Children.OfType<Rectangle>().Where(r => (string?)r.Tag == "capture").ToList())
            {
                w.Canvas.Children.Remove(old);
            }
        }

        if (region is not { } r || _layout is null)
        {
            return;
        }

        foreach (var w in _windows)
        {
            var b = w.Display.Bounds;
            var x0 = Math.Max(r.X, b.X);
            var y0 = Math.Max(r.Y, b.Y);
            var x1 = Math.Min(r.Right, b.Right);
            var y1 = Math.Min(r.Bottom, b.Bottom);
            if (x1 <= x0 || y1 <= y0)
            {
                continue;
            }

            var tl = CoordinateMapper.PhysicalToMonitorDip(_layout, new PhysicalPoint(x0, y0));
            var s = w.Display.DpiScale;
            var rect = new Rectangle { Width = (x1 - x0) / s, Height = (y1 - y0) / s, Stroke = BorderBrush, StrokeThickness = 3, Tag = "capture" };
            Canvas.SetLeft(rect, tl.X);
            Canvas.SetTop(rect, tl.Y);
            w.Canvas.Children.Add(rect);
        }
    }

    /// <summary>Draw a command: click rings, drag lines, scroll arrows, typed text and key chords.</summary>
    public void ShowAction(ActionPreview a)
    {
        var brush = a.DryRun ? DryRunBrush : LiveBrush;
        var tag = a.DryRun ? "DRY RUN · " : "";
        var points = a.Events.OfType<MouseMoveEvent>().Select(m => m.To).ToList();
        switch (a.Parsed)
        {
            case ClickLine or DoubleClickLine or MoveLine when points.Count > 0:
                Marker(points[0], brush, tag + Short(a.Line), a.Parsed is MoveLine ? 8 : 16);
                break;
            case DragLine when points.Count >= 2:
                Line(points[0], points[1], brush);
                Marker(points[1], brush, tag + "drag", 12);
                break;
            case ScrollLine s when points.Count > 0:
                Marker(points[0], brush, tag + $"scroll {s.Dx} {s.Dy}", 10);
                break;
            case TypeLine t:
                Bubble(tag + $"type \"{Clip(t.Text)}\"", brush);
                break;
            case PressLine p:
                Bubble(tag + "press " + string.Join('+', p.Keys), brush);
                break;
            case HoldLine or ReleaseLine or OpenLine:
                Bubble(tag + Short(a.Line), brush);
                break;
            case { IsElement: true } when a.ElementBounds is { } r:
                Box(r, brush, tag + Short(a.Line));
                break;
        }
    }

    public void ShowTarget(PhysicalPoint p) => Marker(p, Frozen(Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF)), "", 22);

    public void Ink(InkDraw ink, FrameMapping? map)
    {
        if (ink.Shape == "clear")
        {
            foreach (var w in _windows)
            {
                w.Canvas.Children.OfType<Shape>().Where(s => (string?)s.Tag == "ink").ToList().ForEach(s => w.Canvas.Children.Remove(s));
            }

            return;
        }

        if (map is not { } m || !ink.Params.TryGetPropertyValue("x", out var xn) || !ink.Params.TryGetPropertyValue("y", out var yn))
        {
            return;
        }

        try
        {
            var p = CoordinateMapper.FrameToPhysical(m, (long)xn!.GetValue<double>(), (long)yn!.GetValue<double>());
            Marker(p, LiveBrush, "", 18);
        }
        catch (Exception e) when (e is CoordinateException or InvalidOperationException or FormatException)
        {
        }
    }

    public void ClearAll()
    {
        foreach (var w in _windows)
        {
            w.Canvas.Children.OfType<Shape>().Where(s => (string?)s.Tag != "capture").ToList().ForEach(s => w.Canvas.Children.Remove(s));
        }
    }

    public void Dispose()
    {
        foreach (var w in _windows)
        {
            w.Close();
        }

        _windows.Clear();
    }

    private OverlayWindow? Primary => _windows.FirstOrDefault(w => w.Display.IsPrimary) ?? _windows.FirstOrDefault();

    private (OverlayWindow Window, Point Dip)? Locate(PhysicalPoint p)
    {
        if (_layout is null)
        {
            return null;
        }

        var dip = CoordinateMapper.PhysicalToMonitorDip(_layout, p);
        var w = _windows.FirstOrDefault(x => x.Display.Id == dip.DisplayId);
        return w is null ? null : (w, new Point(dip.X, dip.Y));
    }

    private void Marker(PhysicalPoint p, Brush brush, string label, double radius)
    {
        if (Locate(p) is not { } at)
        {
            return;
        }

        at.Window.AddTransient(OverlayWindow.Ring(at.Dip, radius, brush), MarkerTtl);
        at.Window.AddTransient(OverlayWindow.Ring(at.Dip, 2.5, brush, 5), MarkerTtl);
        if (label.Length > 0)
        {
            var text = Label(label, brush);
            Canvas.SetLeft(text, at.Dip.X + radius + 6);
            Canvas.SetTop(text, at.Dip.Y - 10);
            at.Window.AddTransient(text, MarkerTtl);
        }
    }

    private void Line(PhysicalPoint a, PhysicalPoint b, Brush brush)
    {
        if (Locate(a) is not { } start || Locate(b) is not { } end || start.Window != end.Window)
        {
            return; // drags across monitors draw only their end marker
        }

        start.Window.AddTransient(new Line { X1 = start.Dip.X, Y1 = start.Dip.Y, X2 = end.Dip.X, Y2 = end.Dip.Y, Stroke = brush, StrokeThickness = 3, StrokeDashArray = [4, 3] }, MarkerTtl);
    }

    private void Box(PhysicalRect r, Brush brush, string label)
    {
        if (Locate(new PhysicalPoint(r.X, r.Y)) is not { } at)
        {
            return;
        }

        var s = at.Window.Display.DpiScale;
        var rect = new Rectangle { Width = r.Width / s, Height = r.Height / s, Stroke = brush, StrokeThickness = 3, RadiusX = 4, RadiusY = 4 };
        Canvas.SetLeft(rect, at.Dip.X);
        Canvas.SetTop(rect, at.Dip.Y);
        at.Window.AddTransient(rect, MarkerTtl);
        var text = Label(label, brush);
        Canvas.SetLeft(text, at.Dip.X);
        Canvas.SetTop(text, at.Dip.Y + (r.Height / s) + 4);
        at.Window.AddTransient(text, MarkerTtl);
    }

    private void Bubble(string label, Brush brush)
    {
        if (Primary is not { } w)
        {
            return;
        }

        var text = Label(label, brush);
        Canvas.SetLeft(text, 16);
        Canvas.SetBottom(text, 56);
        w.AddTransient(text, MarkerTtl);
    }

    private static TextBlock Label(string text, Brush accent) => new()
    {
        Text = text,
        Foreground = Brushes.White,
        Background = Frozen(Color.FromArgb(0xD8, 0x14, 0x18, 0x26)),
        Padding = new Thickness(6, 2, 6, 2),
        FontSize = 12,
        Effect = null,
        Tag = accent,
    };

    private static string Short(string line) => line.Length > 60 ? line[..60] + "…" : line;

    private static string Clip(string text) => text.Length > 40 ? text[..40] + "…" : text;

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
