using Nosedive.Core.Geometry;
using Nosedive.Core.Session;
using Nosedive.Windows.Interop;

namespace Nosedive.Windows.Capture;

/// <summary>
/// Captures what the scope allows: one monitor, all monitors stitched, or one app's window.
/// Windows.Graphics.Capture first; DXGI Desktop Duplication as the monitor fallback. A window
/// capture fails closed: no visible window of the bound process (same pid and start time), no frame.
/// </summary>
internal sealed class WindowsScreenSource : IScreenSource, IDisposable
{
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(2);
    private readonly Lazy<WgcCapturer?> _wgc = new(() => WgcCapturer.IsSupported ? new WgcCapturer() : null);

    public event Action<string>? Notice;

    public DisplayLayout GetLayout() => Displays.Layout();

    public Task<CapturedFrame?> CaptureAsync(CaptureScope scope, int maxLongEdge, CancellationToken ct) =>
        Task.Run(() => Capture(scope, maxLongEdge), ct);

    public void Dispose()
    {
        if (_wgc.IsValueCreated)
        {
            _wgc.Value?.Dispose();
        }
    }

    private CapturedFrame? Capture(CaptureScope scope, int maxLongEdge)
    {
        var layout = GetLayout();
        switch (scope)
        {
            case MonitorScope m:
                {
                    var display = layout.ById(m.DisplayId) ?? layout.Primary;
                    var pixels = CaptureMonitor(layout, display);
                    if (pixels is null)
                    {
                        return null;
                    }

                    var (jpeg, w, h) = JpegEncoder.Encode(pixels.Value.Bgra, pixels.Value.Width, pixels.Value.Height, pixels.Value.Stride, maxLongEdge);
                    return new CapturedFrame(jpeg, w, h, display.Bounds, display.Id, 0);
                }

            case AllMonitorsScope:
                {
                    var vs = layout.VirtualScreen;
                    var stride = (int)vs.Width * 4;
                    var canvas = new byte[stride * (int)vs.Height];
                    foreach (var d in layout.Displays)
                    {
                        if (CaptureMonitor(layout, d) is { } p)
                        {
                            JpegEncoder.Blit(p.Bgra, Math.Min(p.Width, (int)d.Bounds.Width), Math.Min(p.Height, (int)d.Bounds.Height), p.Stride, canvas, stride, (int)(d.Bounds.X - vs.X), (int)(d.Bounds.Y - vs.Y));
                        }
                    }

                    var (jpeg, w, h) = JpegEncoder.Encode(canvas, (int)vs.Width, (int)vs.Height, stride, maxLongEdge);
                    return new CapturedFrame(jpeg, w, h, vs, layout.Primary.Id, 0);
                }

            case WindowScope ws:
                {
                    var app = ws.App;
                    if (Win32Windows.StartTicks(app.ProcessId) != app.ProcessStartTicks)
                    {
                        Notice?.Invoke($"{app.Name} closed: capture stopped.");
                        return null; // the pid is gone or reused: never capture a stranger
                    }

                    var window = Win32Windows.TopLevel(app.ProcessId) is { Count: > 0 } windows ? windows[0] : null;
                    if (window is null || _wgc.Value is null)
                    {
                        return null;
                    }

                    var p = _wgc.Value.CaptureWindow(window.Handle, FrameTimeout);
                    if (p is null)
                    {
                        return null;
                    }

                    // WGC frames are the window's own surface; map them onto its visible bounds.
                    var (jpeg, w, h) = JpegEncoder.Encode(p.Value.Bgra, p.Value.Width, p.Value.Height, p.Value.Stride, maxLongEdge);
                    var region = new PhysicalRect(window.Bounds.X, window.Bounds.Y, p.Value.Width, p.Value.Height);
                    var display = layout.Showing(region);
                    return new CapturedFrame(jpeg, w, h, region, display.Id, 1);
                }

            default:
                return null;
        }
    }

    private (byte[] Bgra, int Width, int Height, int Stride)? CaptureMonitor(DisplayLayout layout, DisplayInfo display)
    {
        var native = Displays.ForDisplay(layout, display.Id);
        if (native is null)
        {
            return null;
        }

        try
        {
            if (_wgc.Value?.CaptureMonitor(native.Handle, FrameTimeout) is { } p)
            {
                return p;
            }
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or SharpGen.Runtime.SharpGenException)
        {
            Notice?.Invoke("Windows.Graphics.Capture failed; using DXGI Desktop Duplication. " + e.Message);
        }

        return DxgiDuplicationCapturer.CaptureMonitor(native.DeviceName, FrameTimeout);
    }
}
