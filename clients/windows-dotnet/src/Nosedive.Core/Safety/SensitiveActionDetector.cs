using System.Text.RegularExpressions;
using Nosedive.Core.Commands;

namespace Nosedive.Core.Safety;

/// <summary>
/// The client's own check for lines that send, delete, buy or pay, independent of the brain's
/// risk gate. A hit means the line needs an explicit user click in a native dialog before it runs,
/// even if the brain didn't ask. It errs on the side of asking.
/// </summary>
public static partial class SensitiveActionDetector
{
    [GeneratedRegex(@"\b(send|sent|submit|post|publish|reply|forward|delete|remove|erase|trash|discard|wipe|format|uninstall|buy|purchase|order|checkout|check out|pay|payment|transfer|donate|subscribe|confirm|place order|book|sign|approve|withdraw)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RiskyWords();

    /// <summary>Why a line needs the user's click, or null if the client sees no reason.</summary>
    /// <param name="line">The parsed line.</param>
    /// <param name="elementText">For element lines: the element's role, title and label as the table shows them.</param>
    /// <param name="focusedText">For key presses: what the focused element is (role and title), if known.</param>
    public static string? Check(ParsedLine line, string? elementText = null, string? focusedText = null)
    {
        switch (line)
        {
            case PressElementLine when elementText is not null && RiskyWords().IsMatch(elementText):
                return $"presses \"{elementText}\"";
            case PressLine p when IsDestructiveChord(p.Keys):
                return $"presses {string.Join('+', p.Keys)}";
            case PressLine p when IsSubmitKey(p.Keys) && focusedText is not null && RiskyWords().IsMatch(focusedText):
                return $"presses {string.Join('+', p.Keys)} on \"{focusedText}\"";
            default:
                return null;
        }
    }

    private static bool IsSubmitKey(IReadOnlyList<string> keys) =>
        keys.Count >= 1 && keys[^1] is "enter" or "return";

    /// <summary>Shift+Delete (permanent delete in Explorer and mail) and Ctrl+Enter (send in most mail apps).</summary>
    private static bool IsDestructiveChord(IReadOnlyList<string> keys)
    {
        var set = keys.Select(k => k switch { "control" => "ctrl", _ => k }).ToHashSet(StringComparer.Ordinal);
        return (set.Contains("shift") && (set.Contains("delete") || set.Contains("del"))) ||
               (set.Contains("ctrl") && (set.Contains("enter") || set.Contains("return")));
    }
}
