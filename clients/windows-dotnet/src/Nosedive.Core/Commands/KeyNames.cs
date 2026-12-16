namespace Nosedive.Core.Commands;

/// <summary>
/// Key names the brain writes, mapped to Windows virtual-key codes. The brain plans with
/// <c>platform: "windows"</c>, so <c>ctrl</c> is Control and <c>cmd</c>/<c>win</c>/<c>super</c> is the Windows key.
/// Printable characters not in the table are resolved on the device with VkKeyScanEx (the user's layout).
/// </summary>
public static class KeyNames
{
    private static readonly Dictionary<string, ushort> Table = Build();

    public static bool TryGetVirtualKey(string name, out ushort vk)
    {
        if (Table.TryGetValue(name.ToLowerInvariant(), out vk))
        {
            return true;
        }

        if (name.Length == 1 && char.IsAsciiLetterOrDigit(name[0]))
        {
            vk = char.ToUpperInvariant(name[0]);
            return true;
        }

        vk = 0;
        return false;
    }

    /// <summary>Modifier names as the brain names them on Windows (ctrl, alt, shift, win) for <c>client.state.held</c>.</summary>
    public static string? ModifierName(ushort vk) => vk switch
    {
        0x10 or 0xA0 or 0xA1 => "shift",
        0x11 or 0xA2 or 0xA3 => "ctrl",
        0x12 or 0xA4 or 0xA5 => "alt",
        0x5B or 0x5C => "win",
        _ => null,
    };

    public static bool IsExtended(ushort vk) => vk is
        0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or 0x2D or 0x2E or
        0x5B or 0x5C or 0x5D or 0x6F or 0x90 or 0xA3 or 0xA5;

    private static Dictionary<string, ushort> Build()
    {
        var t = new Dictionary<string, ushort>(StringComparer.Ordinal)
        {
            ["ctrl"] = 0xA2, ["control"] = 0xA2, ["lctrl"] = 0xA2, ["leftctrl"] = 0xA2, ["rctrl"] = 0xA3, ["rightctrl"] = 0xA3,
            ["alt"] = 0xA4, ["option"] = 0xA4, ["opt"] = 0xA4, ["lalt"] = 0xA4, ["ralt"] = 0xA5, ["rightalt"] = 0xA5, ["altgr"] = 0xA5,
            ["shift"] = 0xA0, ["lshift"] = 0xA0, ["rshift"] = 0xA1, ["rightshift"] = 0xA1,
            ["cmd"] = 0x5B, ["command"] = 0x5B, ["win"] = 0x5B, ["windows"] = 0x5B, ["super"] = 0x5B, ["meta"] = 0x5B, ["lwin"] = 0x5B, ["rwin"] = 0x5C,
            ["enter"] = 0x0D, ["return"] = 0x0D, ["tab"] = 0x09, ["space"] = 0x20, ["spacebar"] = 0x20,
            ["escape"] = 0x1B, ["esc"] = 0x1B, ["backspace"] = 0x08, ["delete"] = 0x2E, ["del"] = 0x2E, ["forwarddelete"] = 0x2E,
            ["insert"] = 0x2D, ["ins"] = 0x2D, ["home"] = 0x24, ["end"] = 0x23,
            ["pageup"] = 0x21, ["pgup"] = 0x21, ["page_up"] = 0x21, ["pagedown"] = 0x22, ["pgdn"] = 0x22, ["page_down"] = 0x22,
            ["left"] = 0x25, ["arrowleft"] = 0x25, ["up"] = 0x26, ["arrowup"] = 0x26, ["right"] = 0x27, ["arrowright"] = 0x27, ["down"] = 0x28, ["arrowdown"] = 0x28,
            ["capslock"] = 0x14, ["numlock"] = 0x90, ["scrolllock"] = 0x91, ["printscreen"] = 0x2C, ["prtsc"] = 0x2C, ["pause"] = 0x13,
            ["menu"] = 0x5D, ["apps"] = 0x5D, ["contextmenu"] = 0x5D,
            ["volumeup"] = 0xAF, ["volumedown"] = 0xAE, ["mute"] = 0xAD, ["volumemute"] = 0xAD,
            ["playpause"] = 0xB3, ["nexttrack"] = 0xB0, ["prevtrack"] = 0xB1,
        };
        for (var i = 1; i <= 24; i++)
        {
            t["f" + i] = (ushort)(0x70 + i - 1);
        }

        return t;
    }
}
