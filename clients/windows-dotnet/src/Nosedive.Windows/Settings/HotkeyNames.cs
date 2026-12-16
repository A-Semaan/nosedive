namespace Nosedive.Windows.Settings;

/// <summary>Push-to-talk shortcuts offered in Settings (RegisterHotKey modifiers and virtual-key codes).</summary>
public static class HotkeyNames
{
    private const uint Alt = 0x0001, Ctrl = 0x0002, Shift = 0x0004, Win = 0x0008;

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
            >= 0x70 and <= 0x87 => "F" + (key - 0x6F),
            >= 0x30 and <= 0x5A => ((char)key).ToString(),
            _ => $"key 0x{key:X2}",
        });
        return string.Join('+', parts);
    }
}
