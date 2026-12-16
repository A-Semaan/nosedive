using Nosedive.Core.Geometry;
using Nosedive.Core.Protocol;

namespace Nosedive.Core.Accessibility;

/// <summary>
/// Builds the numbered element table (<c>ax.elements</c>) for the bound target app:
/// enabled controls, then disabled ones, then text and images, each in reading order
/// (top to bottom, then left to right), at most <see cref="MaxElements"/>. Secure fields
/// and their subtrees, other processes' elements and elements whose centre is off-frame are left out.
/// </summary>
public static class ElementTableBuilder
{
    public const int MaxElements = 150;
    public const int MaxValueChars = 200;

    private static readonly HashSet<string> Controls =
        ["button", "field", "link", "tab", "menuitem", "cell", "row", "checkbox", "radio", "combobox", "slider", "document", "terminal"];

    private static readonly HashSet<string> Content = ["text", "image"];

    public static (IReadOnlyList<AxElement> Elements, bool Truncated) Build(IEnumerable<AxNode> roots, int targetProcessId, FrameMapping map)
    {
        var found = new List<(int Group, int Y, int X, AxNode Node, (int X, int Y, int W, int H) Rect)>();
        foreach (var root in roots)
        {
            Walk(root, targetProcessId, map, found);
        }

        var ordered = found.OrderBy(f => f.Group).ThenBy(f => f.Y).ThenBy(f => f.X).ToList();
        var table = ordered.Take(MaxElements).Select((f, i) => new AxElement
        {
            N = i + 1,
            Role = f.Node.Role,
            Title = NonEmpty(f.Node.Title),
            Label = NonEmpty(f.Node.Label),
            Placeholder = NonEmpty(f.Node.Placeholder),
            Id = NonEmpty(f.Node.AutomationId),
            Value = f.Node.Value is { Length: > 0 } v ? Clip(v) : null,
            Enabled = f.Node.Enabled ? null : false,
            X = f.Rect.X,
            Y = f.Rect.Y,
            W = f.Rect.W,
            H = f.Rect.H,
        }).ToList();
        return (table, ordered.Count > MaxElements);
    }

    private static void Walk(AxNode n, int pid, FrameMapping map, List<(int, int, int, AxNode, (int, int, int, int))> output)
    {
        if (n.IsSecure || n.ProcessId != pid)
        {
            return; // the whole subtree
        }

        var rect = CoordinateMapper.PhysicalToFrameRect(map, n.Bounds);
        var cx = rect.X + (rect.W / 2);
        var cy = rect.Y + (rect.H / 2);
        var inside = !n.IsOffscreen && rect.W > 0 && rect.H > 0 && map.ContainsPixel(cx, cy);
        int? group = Controls.Contains(n.Role) ? (n.Enabled ? 0 : 1) : Content.Contains(n.Role) ? 2 : null;
        if (group is { } g && inside)
        {
            output.Add((g, rect.Y, rect.X, n, rect));
        }

        foreach (var c in n.Children)
        {
            Walk(c, pid, map, output);
        }
    }

    private static string? NonEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string Clip(string v) => v.Length <= MaxValueChars ? v : v[..MaxValueChars];

    /// <summary>Whether an element read now is the same one the table listed (same role, names and frame, within 1 px).</summary>
    public static bool SameElement(AxElement a, AxElement b) =>
        a.Role == b.Role && a.Title == b.Title && a.Label == b.Label && a.Placeholder == b.Placeholder && a.Id == b.Id &&
        Math.Abs(a.X - b.X) <= 1 && Math.Abs(a.Y - b.Y) <= 1 && Math.Abs(a.W - b.W) <= 1 && Math.Abs(a.H - b.H) <= 1;
}
