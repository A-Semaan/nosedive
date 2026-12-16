using Nosedive.Core.Commands;
using Nosedive.Core.Geometry;

namespace Nosedive.Core.Tests;

public sealed class CommandLineTests
{
    [Fact]
    public void Parses_the_demo_script()
    {
        Assert.Equal(new MoveLine(640, 360), CommandLine.Parse("move 640 360"));
        Assert.Equal(new ClickLine(640, 360, MouseButton.Left, 1), CommandLine.Parse("click 640 360"));
        Assert.Equal(new TypeLine("hello from Freefall"), CommandLine.Parse("type \"hello from Freefall\""));
        Assert.Equal(new NoInputLine("say"), CommandLine.Parse("say \"This is a dry run.\""));
        Assert.Equal(new NoInputLine("done"), CommandLine.Parse("done \"finished\""));
    }

    [Theory]
    [InlineData("click 10, 20 right x2", 10, 20, MouseButton.Right, 2)]
    [InlineData("rightclick 5 6", 5, 6, MouseButton.Right, 1)]
    [InlineData("click 1.5 2.5", 2, 2, MouseButton.Left, 1)] // half to even, like Python
    [InlineData("click -3 4 middle", -3, 4, MouseButton.Middle, 1)]
    public void Click_options(string line, long x, long y, MouseButton b, int n) =>
        Assert.Equal(new ClickLine(x, y, b, n), CommandLine.Parse(line));

    [Fact]
    public void Aliases_mean_what_the_brain_checked()
    {
        Assert.Equal(new DoubleClickLine(1, 2), CommandLine.Parse("doubleclick 1 2"));
        Assert.Equal(new MoveLine(1, 2), CommandLine.Parse("hover 1 2"));
        Assert.Equal(new PressLine(["ctrl", "t"]), CommandLine.Parse("hotkey ctrl+t"));
        Assert.Equal(new PressLine(["ctrl", "shift", "t"]), CommandLine.Parse("press Ctrl + Shift + T"));
        Assert.Equal(new PressLine(["ctrl", "+"]), CommandLine.Parse("press ctrl++"));
        Assert.Equal(new PressLine(["enter"]), CommandLine.Parse("key enter"));
        Assert.Equal(new WaitLine(500), CommandLine.Parse("sleep 500"));
        Assert.Equal(new TypeLine("hi"), CommandLine.Parse("write hi"));
        Assert.Equal(new TypeLine("a b"), CommandLine.Parse("type: \"a b\""));
    }

    [Fact]
    public void Text_escapes()
    {
        Assert.Equal(new TypeLine("hello \"you\"\n"), CommandLine.Parse("type \"hello \\\"you\\\"\\n\""));
        Assert.Equal(new TypeLine("tab\there"), CommandLine.Parse("type 'tab\\there'"));
        Assert.Equal("C:\\x", ((TypeLine)CommandLine.Parse("type \"C:\\x\"")).Text); // unknown escape kept
        Assert.Throws<CommandParseException>(() => CommandLine.Parse("type \"unterminated"));
        Assert.Throws<CommandParseException>(() => CommandLine.Parse("type \"\""));
        Assert.Throws<CommandParseException>(() => CommandLine.Parse("type \"" + new string('x', 2001) + "\""));
    }

    [Fact]
    public void Elements()
    {
        Assert.Equal(new PressElementLine(3), CommandLine.Parse("press #3"));
        Assert.Equal(new PressElementLine(3), CommandLine.Parse("click #3"));
        Assert.Equal(new TypeElementLine(2, "Jev"), CommandLine.Parse("type #2 \"Jev\""));
        Assert.Equal(new FocusElementLine(9), CommandLine.Parse("focus #9"));
        Assert.Throws<CommandParseException>(() => CommandLine.Parse("type #2 Jev"));
        Assert.Throws<CommandParseException>(() => CommandLine.Parse("press #0"));
        Assert.Throws<CommandParseException>(() => CommandLine.Parse("press #3x"));
        Assert.Throws<CommandParseException>(() => CommandLine.Parse("rightclick #3"));
        Assert.True(CommandLine.Parse("press #1").IsElement);
    }

    [Fact]
    public void Holds_waits_opens_and_errors()
    {
        Assert.Equal(new HoldLine("mouse_left"), CommandLine.Parse("hold mouse"));
        Assert.Equal(new ReleaseLine("mouse_right"), CommandLine.Parse("release mouse right"));
        Assert.Equal(new HoldLine("shift"), CommandLine.Parse("hold Shift"));
        Assert.Equal(new OpenLine("Notepad"), CommandLine.Parse("open \"Notepad\""));
        Assert.Throws<CommandParseException>(() => CommandLine.Parse("wait 10001"));
        Assert.Throws<CommandParseException>(() => CommandLine.Parse("open \"\""));
        Assert.Throws<CommandParseException>(() => CommandLine.Parse("explode 1 2"));
        Assert.Throws<CommandParseException>(() => CommandLine.Parse("click2 1 2"));
        Assert.Throws<CommandParseException>(() => CommandLine.Parse("click 1"));
        Assert.Throws<CommandParseException>(() => CommandLine.Parse("click 1e3 2"));
        Assert.Throws<CommandParseException>(() => CommandLine.Parse("click 1 2 sideways"));
        Assert.Throws<CommandParseException>(() => CommandLine.Parse(""));
        Assert.False(CommandLine.Parse("wait 5").PostsInput);
        Assert.False(CommandLine.Parse("inspect").PostsInput);
        Assert.True(CommandLine.TryParse("move 1 2", out var ok, out _) && ok is MoveLine);
        Assert.False(CommandLine.TryParse("nope", out _, out var err));
        Assert.Contains("unknown verb", err, StringComparison.Ordinal);
    }

    [Fact]
    public void Plans_events_at_pixel_centres()
    {
        var map = new FrameMapping(new PhysicalRect(-1920, 0, 1920, 1080), 960, 540);
        var events = EventPlanner.Plan(CommandLine.Parse("click 10 20 x2"), map);
        Assert.Equal(["mouse_move -1899.0 41.0", "mouse_down left", "mouse_up left", "mouse_down left", "mouse_up left"], events.Select(e => e.Describe()));
        Assert.Equal(["key_down ctrl", "key_down shift", "key_down t", "key_up t", "key_up shift", "key_up ctrl"],
            EventPlanner.Plan(CommandLine.Parse("press ctrl+shift+t"), map).Select(e => e.Describe()));
        Assert.Equal(["mouse_move -1919.0 1.0", "mouse_down left", "mouse_move -1.0 1079.0", "mouse_up left"],
            EventPlanner.Plan(CommandLine.Parse("drag 0 0 959 539"), map).Select(e => e.Describe()));
        Assert.Equal(["unicode 5 chars"], EventPlanner.Plan(CommandLine.Parse("type \"héllo\""), map).Select(e => e.Describe()));
        Assert.Throws<CoordinateException>(() => EventPlanner.Plan(CommandLine.Parse("click 960 0"), map));
    }

    [Fact]
    public void Held_input_is_let_go_where_the_button_went_down()
    {
        var held = new HeldInput();
        var down = new PhysicalPoint(10, 10);
        foreach (var e in new PlannedEvent[] { new MouseMoveEvent(down), new MouseDownEvent(MouseButton.Left), new MouseMoveEvent(new PhysicalPoint(50, 50)), new KeyDownEvent("ctrl"), new KeyDownEvent("shift") })
        {
            held.Apply(e);
        }

        Assert.Equal(["ctrl", "shift", "mouse_left"], held.Names());
        Assert.Equal(["mouse_move 10.0 10.0", "mouse_up left", "key_up shift", "key_up ctrl"], held.LetGoEvents().Select(e => e.Describe()));
        Assert.Equal(["mouse_up left", "key_up shift", "key_up ctrl"], held.ReleaseEvents().Select(e => e.Describe()));
        held.Clear();
        Assert.True(held.IsEmpty);
    }

    [Fact]
    public void Key_names_map_to_virtual_keys()
    {
        Assert.True(KeyNames.TryGetVirtualKey("cmd", out var win) && win == 0x5B);
        Assert.True(KeyNames.TryGetVirtualKey("Return", out var enter) && enter == 0x0D);
        Assert.True(KeyNames.TryGetVirtualKey("f12", out var f12) && f12 == 0x7B);
        Assert.True(KeyNames.TryGetVirtualKey("a", out var a) && a == 'A');
        Assert.False(KeyNames.TryGetVirtualKey("@", out _));
        Assert.Equal("ctrl", KeyNames.ModifierName(0xA3));
        Assert.True(KeyNames.IsExtended(0x25));
    }

}
