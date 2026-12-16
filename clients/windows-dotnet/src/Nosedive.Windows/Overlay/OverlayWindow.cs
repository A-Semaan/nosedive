using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using global::Windows.Win32;
using global::Windows.Win32.Foundation;
using global::Windows.Win32.UI.WindowsAndMessaging;
using Nosedive.Core.Geometry;

namespace Nosedive.Windows.Overlay;

/// <summary>
/// A topmost, transparent, click-through window covering exactly one monitor
/// (WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE). It is placed in
/// physical pixels with SetWindowPos, and draws in that monitor's DIPs, so it lines up on
/// mixed-DPI layouts. It never takes focus or input.
/// </summary>
internal sealed class OverlayWindow : Window
{
    private readonly Canvas _canvas = new() { IsHitTestVisible = false };

    public OverlayWindow(DisplayInfo display)
    {
        Display = display;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        ResizeMode = ResizeMode.NoResize;
        Title = "Nosedive overlay";
        Content = _canvas;
        var (w, h) = CoordinateMapper.MonitorSizeInDips(display);
        Width = w;
        Height = h;
        SourceInitialized += (_, _) => MakeClickThrough();
    }

    public DisplayInfo Display { get; }

    public Canvas Canvas => _canvas;

    public void Clear() => _canvas.Children.Clear();

    /// <summary>Add a shape that fades out after <paramref name="ttl"/>.</summary>
    public void AddTransient(UIElement element, TimeSpan ttl)
    {
        _canvas.Children.Add(element);
        var fade = new DoubleAnimation(1, 0, new Duration(TimeSpan.FromMilliseconds(400))) { BeginTime = ttl };
        fade.Completed += (_, _) => _canvas.Children.Remove(element);
        element.BeginAnimation(OpacityProperty, fade);
    }

    public static Shape Ring(Point centre, double radius, Brush stroke, double thickness = 3)
    {
        var e = new Ellipse { Width = radius * 2, Height = radius * 2, Stroke = stroke, StrokeThickness = thickness };
        Canvas.SetLeft(e, centre.X - radius);
        Canvas.SetTop(e, centre.Y - radius);
        return e;
    }

    private void MakeClickThrough()
    {
        var hwnd = new HWND(new WindowInteropHelper(this).Handle);
        var ex = (WINDOW_EX_STYLE)PInvoke.GetWindowLong(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        ex |= WINDOW_EX_STYLE.WS_EX_LAYERED | WINDOW_EX_STYLE.WS_EX_TRANSPARENT | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW | WINDOW_EX_STYLE.WS_EX_NOACTIVATE;
        _ = PInvoke.SetWindowLong(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (int)ex);
        var b = Display.Bounds;
        PInvoke.SetWindowPos(hwnd, new HWND(-1) /* HWND_TOPMOST */, (int)b.X, (int)b.Y, (int)b.Width, (int)b.Height,
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW);
    }
}
