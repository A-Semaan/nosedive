using Nosedive.Core.Geometry;

namespace Nosedive.Core.Tests;

public sealed class CoordinateMapperTests
{
    /// <summary>
    /// A mixed-DPI layout: a 4K primary at 150 %, a 1080p monitor at 100 % to its left
    /// (negative x), and a 1440p monitor at 125 % above the primary (negative y).
    /// </summary>
    private static DisplayLayout Mixed() => DisplayLayout.Create(
    [
        (new PhysicalRect(-1920, 600, 1920, 1080), 1.0, false, "left"),
        (new PhysicalRect(0, 0, 3840, 2160), 1.5, true, "primary"),
        (new PhysicalRect(640, -1440, 2560, 1440), 1.25, false, "top"),
    ]);

    [Fact]
    public void Primary_is_display_1_and_others_are_numbered_left_to_right()
    {
        var layout = Mixed();
        Assert.Equal(["primary", "left", "top"], layout.Displays.Select(d => d.DeviceName));
        Assert.Equal([1u, 2u, 3u], layout.Displays.Select(d => d.Id));
        Assert.Equal(new PhysicalRect(-1920, -1440, 5760, 3600), layout.VirtualScreen);
    }

    [Fact]
    public void Wire_displays_are_physical_pixels_with_scale_1()
    {
        var left = Mixed().ById(2)!.ToWire();
        Assert.Equal((1920d, 1080d, 1d), (left.WidthPt, left.HeightPt, left.Scale));
        Assert.Equal([-1920d, 600d], left.Origin);
    }

    [Fact]
    public void Frame_pixels_map_to_pixel_centres_on_a_negative_origin_monitor()
    {
        var map = new FrameMapping(new PhysicalRect(-1920, 600, 1920, 1080), 1280, 720);
        var p = CoordinateMapper.FrameToPhysical(map, 0, 0);
        Assert.Equal(new PhysicalPoint(-1919.25, 600.75), p);
        var last = CoordinateMapper.FrameToPhysical(map, 1279, 719);
        Assert.True(last.X < 0 && last.Y < 1680);
        Assert.Equal((0, 0), CoordinateMapper.PhysicalToFrame(map, p));
        Assert.Null(CoordinateMapper.PhysicalToFrame(map, new PhysicalPoint(10, 10)));
        Assert.Throws<CoordinateException>(() => CoordinateMapper.FrameToPhysical(map, 1280, 0));
        Assert.Throws<CoordinateException>(() => CoordinateMapper.FrameToPhysical(map, -1, 0));
    }

    [Fact]
    public void Round_trip_through_frames_is_within_one_source_pixel()
    {
        var map = new FrameMapping(new PhysicalRect(0, 0, 3840, 2160), 1920, 1080);
        for (var x = 0; x < 1920; x += 97)
        {
            var phys = CoordinateMapper.FrameToPhysical(map, x, 539);
            Assert.Equal((x, 539), CoordinateMapper.PhysicalToFrame(map, phys));
        }
    }

    [Fact]
    public void Physical_to_monitor_dips_uses_that_monitors_scale()
    {
        var layout = Mixed();
        Assert.Equal(new MonitorDipPoint(1, 100, 200), CoordinateMapper.PhysicalToMonitorDip(layout, new PhysicalPoint(150, 300)));
        Assert.Equal(new MonitorDipPoint(2, 1820, 100), CoordinateMapper.PhysicalToMonitorDip(layout, new PhysicalPoint(-100, 700)));
        Assert.Equal(new MonitorDipPoint(3, 80, 40), CoordinateMapper.PhysicalToMonitorDip(layout, new PhysicalPoint(740, -1390)));
        foreach (var p in new[] { new PhysicalPoint(150, 300), new PhysicalPoint(-100, 700), new PhysicalPoint(740, -1390) })
        {
            Assert.Equal(p, CoordinateMapper.MonitorDipToPhysical(layout, CoordinateMapper.PhysicalToMonitorDip(layout, p)));
        }

        Assert.Equal((2560d, 1440d), CoordinateMapper.MonitorSizeInDips(layout.Primary));
    }

    [Fact]
    public void Points_in_gaps_go_to_the_nearest_monitor()
    {
        var layout = Mixed();
        Assert.Equal(2u, layout.At(new PhysicalPoint(-50, 595)).Id); // just above the left monitor
        Assert.Equal(1u, layout.At(new PhysicalPoint(100, -10)).Id); // just above the primary, far from the top monitor
        Assert.Equal(3u, layout.At(new PhysicalPoint(700, -10)).Id); // inside the top monitor
    }

    [Fact]
    public void A_window_belongs_to_the_monitor_showing_most_of_it()
    {
        var layout = Mixed();
        Assert.Equal(2u, layout.Showing(new PhysicalRect(-1500, 700, 1600, 500)).Id);
        Assert.Equal(1u, layout.Showing(new PhysicalRect(-200, 700, 1600, 500)).Id);
    }

    [Fact]
    public void SendInput_absolute_lands_on_the_same_pixel_everywhere()
    {
        var vs = Mixed().VirtualScreen;
        foreach (var p in new[] { new PhysicalPoint(-1920, -1440), new PhysicalPoint(-1, 1679), new PhysicalPoint(0, 0), new PhysicalPoint(3839, 2159), new PhysicalPoint(1234.7, -5.2) })
        {
            var (dx, dy) = CoordinateMapper.PhysicalToSendInputAbsolute(vs, p);
            Assert.InRange(dx, 0, 65535);
            Assert.InRange(dy, 0, 65535);
            Assert.Equal(new PhysicalPoint(Math.Floor(p.X), Math.Floor(p.Y)), CoordinateMapper.SendInputAbsoluteToPhysical(vs, dx, dy));
        }

        Assert.Throws<CoordinateException>(() => CoordinateMapper.PhysicalToSendInputAbsolute(vs, new PhysicalPoint(-1921, 0)));
    }

    [Fact]
    public void Element_rects_map_into_frames()
    {
        var map = new FrameMapping(new PhysicalRect(100, 100, 2000, 1000), 1000, 500);
        Assert.Equal((50, 25, 100, 15), CoordinateMapper.PhysicalToFrameRect(map, new PhysicalRect(200, 150, 200, 29)));
    }

    [Theory]
    [InlineData(3840, 2160, 1920, 1080)]
    [InlineData(1280, 800, 1280, 800)]
    [InlineData(1080, 1920, 1080, 1920)]
    [InlineData(2160, 3840, 1080, 1920)]
    [InlineData(5120, 1440, 1920, 540)]
    public void Frames_fit_1920_keeping_aspect(int w, int h, int ew, int eh) =>
        Assert.Equal((ew, eh), FrameSizing.Fit(w, h));

    [Fact]
    public void Single_or_odd_primary_reports_still_give_one_primary()
    {
        var none = DisplayLayout.Create([(new PhysicalRect(1920, 0, 1920, 1080), 1, false, "b"), (new PhysicalRect(0, 0, 1920, 1080), 1, false, "a")]);
        Assert.Equal("a", none.Primary.DeviceName);
    }
}
