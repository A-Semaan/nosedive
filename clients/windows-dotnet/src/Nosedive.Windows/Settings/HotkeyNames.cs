using System.Windows.Input;

namespace Nosedive.Windows.Settings;

/// <summary>Push-to-talk shortcuts for Settings (RegisterHotKey modifiers and virtual-key codes).</summary>
public static class HotkeyNames
{
    public const uint Alt = 0x0001, Ctrl = 0x0002, Shift = 0x0004, Win = 0x0008;

    public static readonly IReadOnlyList<(uint Modifiers, uint Key)> Presets =
    [
        (Ctrl | Alt, 0x20),   // Ctrl+Alt+Space
        (Ctrl | Shift, 0x20), // Ctrl+Shift+Space
        (Alt | Shift, 0x20),  // Alt+Shift+Space
        (Ctrl | Alt, 0x56),   // Ctrl+Alt+V
        (0, 0x77),            // F8
        (0, 0x78),            // F9
        (0, 0x91),            // Scroll Lock
    ];

    public static string Describe(uint modifiers, uint key)
    {
        var parts = new List<string>();
        if ((modifiers & Ctrl) != 0)
        {
            parts.Add("Ctrl");
        }

        if ((modifiers & Alt) != 0)
        {
            parts.Add("Alt");
        }

        if ((modifiers & Shift) != 0)
        {
            parts.Add("Shift");
        }

        if ((modifiers & Win) != 0)
        {
            parts.Add("Win");
        }

        parts.Add(key switch
        {
            0x20 => "Space",
            0x91 => "Scroll Lock",
            0x13 => "Pause",
            >= 0x70 and <= 0x87 => "F" + (key - 0x6F),
            >= 0x30 and <= 0x5A => ((char)key).ToString(),
            _ => KeyInterop.KeyFromVirtualKey((int)key) is var k && k != System.Windows.Input.Key.None ? k.ToString() : $"key 0x{key:X2}",
        });
        return string.Join('+', parts);
    }

    /// <summary>
    /// Why a recorded shortcut can't be push-to-talk, or null. Esc is the stop switch, and a
    /// letter, digit or Space alone would swallow normal typing everywhere.
    /// </summary>
    public static string? Problem(uint modifiers, uint key)
    {
        if (key == 0x1B)
        {
            return "Esc is the stop switch; pick another key.";
        }

        if (key is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5)
        {
            return "Add a key to the modifiers, for example Ctrl+Shift+Space.";
        }

        var plainTyping = key is 0x20 or 0x0D or 0x08 or 0x09 or (>= 0x30 and <= 0x5A) or (>= 0x60 and <= 0x6F) or (>= 0xBA and <= 0xE2);
        return plainTyping && (modifiers & (Ctrl | Alt | Win)) == 0
            ? "That key alone (or with only Shift) would block normal typing. Add Ctrl or Alt."
            : null;
    }
}
