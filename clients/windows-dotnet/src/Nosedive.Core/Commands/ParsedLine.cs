namespace Nosedive.Core.Commands;

public enum MouseButton
{
    Left,
    Right,
    Middle,
}

/// <summary>One command line from <c>computer.commands</c>, parsed. See <see cref="CommandLine"/>.</summary>
public abstract record ParsedLine
{
    /// <summary>Whether the line posts input (or acts, like <c>open</c>). <c>wait</c> and talk lines don't.</summary>
    public virtual bool PostsInput => true;

    /// <summary>The frame-pixel point the line acts on (the first point for a drag), if any.</summary>
    public virtual (long X, long Y)? Point => null;

    public bool IsElement => this is PressElementLine or TypeElementLine or FocusElementLine;
}

public sealed record MoveLine(long X, long Y) : ParsedLine
{
    public override (long X, long Y)? Point => (X, Y);
}

public sealed record ClickLine(long X, long Y, MouseButton Button, int Count) : ParsedLine
{
    public override (long X, long Y)? Point => (X, Y);
}

public sealed record DoubleClickLine(long X, long Y) : ParsedLine
{
    public override (long X, long Y)? Point => (X, Y);
}

public sealed record DragLine(long X1, long Y1, long X2, long Y2) : ParsedLine
{
    public override (long X, long Y)? Point => (X1, Y1);
}

public sealed record ScrollLine(long X, long Y, long Dx, long Dy) : ParsedLine
{
    public override (long X, long Y)? Point => (X, Y);
}

public sealed record TypeLine(string Text) : ParsedLine;

public sealed record PressLine(IReadOnlyList<string> Keys) : ParsedLine
{
    public bool Equals(PressLine? other) => other is not null && Keys.SequenceEqual(other.Keys);
    public override int GetHashCode() => Keys.Aggregate(17, (h, k) => (h * 31) + k.GetHashCode(StringComparison.Ordinal));
}

public sealed record HoldLine(string Key) : ParsedLine;

public sealed record ReleaseLine(string Key) : ParsedLine;

public sealed record WaitLine(int Milliseconds) : ParsedLine
{
    public override bool PostsInput => false;
}

public sealed record PressElementLine(int N) : ParsedLine;

public sealed record TypeElementLine(int N, string Text) : ParsedLine;

public sealed record FocusElementLine(int N) : ParsedLine;

/// <summary><c>open "App or folder"</c>: no input events, but it acts.</summary>
public sealed record OpenLine(string Target) : ParsedLine;

/// <summary><c>say</c>, <c>done</c>, <c>note</c>, <c>task</c>, <c>inspect</c>, <c>point</c>: nothing is posted.</summary>
public sealed record NoInputLine(string Verb) : ParsedLine
{
    public override bool PostsInput => false;
}
