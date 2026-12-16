using System.Globalization;
using System.Text;

namespace Nosedive.Core.Commands;

/// <summary>
/// Parser for the command lines the brain sends. The grammar matches the brain's
/// own parser and the other clients:
/// <code>
/// move X Y            click X Y [left|right|middle] [x1|x2|x3]   double X Y
/// drag X1 Y1 X2 Y2    scroll X Y DX DY                            type "text"
/// press KEY[+KEY]     hold KEY | release KEY | hold mouse [btn]   wait MS
/// press #N  click #N  type #N "text"  focus #N                    open "App"
/// say / done / note / task / inspect / point ...                  (no input)
/// </code>
/// Arguments may be separated by spaces or commas. Aliases (hotkey, doubleclick,
/// rightclick, hover, sleep, write, ...) arrive as the model wrote them and mean
/// what the brain checked.
/// </summary>
public static class CommandLine
{
    public const int MaxTypeChars = 2_000;
    public const int MaxWaitMs = 10_000;
    public const int MaxOpenChars = 200;

    public static bool TryParse(string line, out ParsedLine? parsed, out string? error)
    {
        try
        {
            parsed = Parse(line);
            error = null;
            return true;
        }
        catch (CommandParseException e)
        {
            parsed = null;
            error = e.Message;
            return false;
        }
    }

    public static ParsedLine Parse(string line)
    {
        line = line.Trim();
        var end = 0;
        while (end < line.Length && (char.IsAsciiLetter(line[end]) || line[end] == '_'))
        {
            end++;
        }

        var word = line[..end];
        var rest = line[end..];
        if (rest.Length > 0 && IsWordChar(rest[0]))
        {
            throw new CommandParseException($"unknown verb {line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()}");
        }

        word = word.ToLowerInvariant();
        var right = word is "rightclick" or "right_click";
        var verb = Canonical(word);
        rest = rest.Trim();

        if (verb == "focus" || (verb is "press" or "click" or "type" && rest.StartsWith('#')))
        {
            return Element(verb, right, rest);
        }

        var quoted = rest.StartsWith(':') ? rest[1..] : rest; // `type: "text"` is accepted too
        var toks = new TokenReader(rest);
        switch (verb)
        {
            case "move":
                return new MoveLine(toks.Int(), toks.Int());
            case "click":
                {
                    var (x, y) = (toks.Int(), toks.Int());
                    var button = right ? MouseButton.Right : MouseButton.Left;
                    var count = 1;
                    foreach (var t in toks.Rest())
                    {
                        switch (t.ToLowerInvariant())
                        {
                            case "left": button = MouseButton.Left; break;
                            case "right": button = MouseButton.Right; break;
                            case "middle": button = MouseButton.Middle; break;
                            case "x1": count = 1; break;
                            case "x2": count = 2; break;
                            case "x3": count = 3; break;
                            default: throw new CommandParseException($"unknown click option {t}");
                        }
                    }

                    return new ClickLine(x, y, button, count);
                }

            case "double":
                return new DoubleClickLine(toks.Int(), toks.Int());
            case "drag":
                return new DragLine(toks.Int(), toks.Int(), toks.Int(), toks.Int());
            case "scroll":
                return new ScrollLine(toks.Int(), toks.Int(), toks.Int(), toks.Int());
            case "type":
                return new TypeLine(Typed(Unquote(quoted)));
            case "press":
                return new PressLine(Combo(rest));
            case "hold":
            case "release":
                {
                    var key = (toks.Next() ?? throw new CommandParseException("missing key")).ToLowerInvariant();
                    if (key == "mouse")
                    {
                        var button = toks.Next()?.ToLowerInvariant() ?? "left";
                        if (button is not ("left" or "right" or "middle"))
                        {
                            throw new CommandParseException($"unknown mouse button \"{button}\"");
                        }

                        key = "mouse_" + button;
                    }

                    return verb == "hold" ? new HoldLine(key) : new ReleaseLine(key);
                }

            case "wait":
                {
                    var ms = toks.Int();
                    return ms is >= 0 and <= MaxWaitMs
                        ? new WaitLine((int)ms)
                        : throw new CommandParseException("wait out of range");
                }

            case "open":
                {
                    var target = Unquote(quoted);
                    if (string.IsNullOrWhiteSpace(target) || target.EnumerateRunes().Count() > MaxOpenChars ||
                        target.Any(char.IsControl))
                    {
                        throw new CommandParseException("open needs an app or folder name");
                    }

                    return new OpenLine(target);
                }

            case "inspect" or "say" or "done" or "note" or "task" or "point":
                return new NoInputLine(verb);
            case "":
                throw new CommandParseException("empty line");
            default:
                throw new CommandParseException($"unknown verb {verb}");
        }
    }

    private static string Canonical(string verb) => verb switch
    {
        "doubleclick" or "double_click" or "dblclick" => "double",
        "rightclick" or "right_click" => "click",
        "mouse_move" or "hover" => "move",
        "key" or "hotkey" or "keypress" => "press",
        "sleep" => "wait",
        "finish" => "done",
        "write" => "type",
        _ => verb,
    };

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static ParsedLine Element(string verb, bool right, string rest)
    {
        if (!rest.StartsWith('#'))
        {
            throw new CommandParseException("missing #N");
        }

        var digits = rest[1..];
        var end = 0;
        while (end < digits.Length && char.IsAsciiDigit(digits[end]))
        {
            end++;
        }

        var tail = digits[end..];
        if (!int.TryParse(digits[..end], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ||
            n is < 1 or > 100_000 || (tail.Length > 0 && IsWordChar(tail[0])))
        {
            throw new CommandParseException("bad element id");
        }

        tail = tail.Trim();
        if (verb == "type")
        {
            return IsQuoted(tail)
                ? new TypeElementLine(n, Typed(Unquote(tail)))
                : throw new CommandParseException("type #N needs quoted text");
        }

        if (right || tail.Length > 0)
        {
            throw new CommandParseException($"{verb} #N takes no options");
        }

        return verb == "focus" ? new FocusElementLine(n) : new PressElementLine(n);
    }

    private static bool IsQuoted(string s) =>
        s.Length >= 2 && (s[0] == '"' || s[0] == '\'') && s[0] == s[^1];

    /// <summary>
    /// Quoted text (<c>"</c> or <c>'</c>, with <c>\\ \" \' \n \t</c> escapes) or the text as written.
    /// An unknown escape stays as it is, so the client types exactly what the brain checked.
    /// </summary>
    internal static string Unquote(string s)
    {
        s = s.Trim();
        if (s.Length == 0 || (s[0] != '"' && s[0] != '\''))
        {
            return s;
        }

        var quote = s[0];
        var escaped = false;
        var closed = false;
        foreach (var c in s.AsSpan(1))
        {
            if (!escaped && c == quote)
            {
                closed = true;
                break;
            }

            escaped = !escaped && c == '\\';
        }

        if (!closed)
        {
            throw new CommandParseException("unterminated string");
        }

        if (!IsQuoted(s))
        {
            return s;
        }

        var sb = new StringBuilder(s.Length);
        var body = s[1..^1];
        for (var i = 0; i < body.Length; i++)
        {
            var c = body[i];
            if (c != '\\')
            {
                sb.Append(c);
                continue;
            }

            if (i + 1 >= body.Length)
            {
                sb.Append('\\');
                break;
            }

            var next = body[++i];
            switch (next)
            {
                case 'n': sb.Append('\n'); break;
                case 't': sb.Append('\t'); break;
                case '"' or '\'' or '\\': sb.Append(next); break;
                default: sb.Append('\\').Append(next); break;
            }
        }

        return sb.ToString();
    }

    private static string Typed(string text)
    {
        var n = text.EnumerateRunes().Count();
        return n switch
        {
            0 => throw new CommandParseException("type needs text"),
            > MaxTypeChars => throw new CommandParseException("text too long"),
            _ => text,
        };
    }

    /// <summary><c>cmd+shift+t</c>, <c>ctrl + t</c>, <c>cmd++</c> (cmd and "+").</summary>
    private static List<string> Combo(string rest)
    {
        if (!rest.Contains('+', StringComparison.Ordinal))
        {
            var first = new TokenReader(rest).Next() ?? throw new CommandParseException("missing key");
            return [first.ToLowerInvariant()];
        }

        var text = string.Concat(rest.Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant();
        var keys = text.Split('+').ToList();
        if (text.EndsWith("++", StringComparison.Ordinal))
        {
            keys.RemoveRange(keys.Count - 2, 2);
            keys.Add("+");
        }

        if (keys.Any(k => k.Length == 0))
        {
            throw new CommandParseException("empty key in combo");
        }

        return keys;
    }

    /// <summary>Arguments separated by whitespace or commas.</summary>
    private sealed class TokenReader(string rest)
    {
        private readonly Queue<string> _tokens = new(
            rest.Split([' ', '\t', '\n', '\r', ','], StringSplitOptions.RemoveEmptyEntries));

        public string? Next() => _tokens.Count > 0 ? _tokens.Dequeue() : null;

        public IEnumerable<string> Rest()
        {
            while (_tokens.Count > 0)
            {
                yield return _tokens.Dequeue();
            }
        }

        /// <summary>A whole or decimal number in the int32 range, rounded half to even. No exponents.</summary>
        public long Int()
        {
            var t = Next() ?? throw new CommandParseException("missing number");
            var unsigned = t.StartsWith('-') ? t[1..] : t;
            var dot = unsigned.IndexOf('.', StringComparison.Ordinal);
            var whole = dot < 0 ? unsigned : unsigned[..dot];
            var part = dot < 0 ? "0" : unsigned[(dot + 1)..];
            if (whole.Length == 0 || part.Length == 0 || !whole.All(char.IsAsciiDigit) || !part.All(char.IsAsciiDigit))
            {
                throw new CommandParseException("not a number");
            }

            var v = double.Parse(t, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
            if (v < int.MinValue || v > int.MaxValue)
            {
                throw new CommandParseException("number out of range");
            }

            return (long)Math.Round(v, MidpointRounding.ToEven);
        }
    }
}

public sealed class CommandParseException(string message) : Exception(message);
