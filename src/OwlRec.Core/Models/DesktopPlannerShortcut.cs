namespace OwlRec.Core.Models;

// Syntax and platform-independent safety rules for the optional desktop planner.
// These values are Win32 virtual keys, not WPF enums or physical scan codes.
public readonly record struct DesktopPlannerShortcut(string Canonical, uint Modifiers, uint VirtualKey)
{
    public const string Default = "F10";
    private const uint Alt = 1, Ctrl = 2, Shift = 4;

    public static string Normalize(string? value) => value == "" ? "" :
        TryParse(value, out var shortcut) ? shortcut.Canonical : Default;

    public static bool TryParse(string? value, out DesktopPlannerShortcut shortcut)
    {
        shortcut = default;
        if (value is null or { Length: 0 or > 64 }) return false;
        var parts = value.Split('+', StringSplitOptions.TrimEntries);
        uint mods = 0;
        foreach (var token in parts[..^1])
        {
            var flag = token.ToUpperInvariant() switch { "ALT" => Alt, "CTRL" or "CONTROL" => Ctrl, "SHIFT" => Shift, _ => 0u };
            if (flag == 0 || (mods & flag) != 0) return false;
            mods |= flag;
        }

        var key = parts[^1].ToUpperInvariant();
        uint vk = 0;
        if (key.Length == 1 && key[0] is (>= 'A' and <= 'Z') or (>= '0' and <= '9')) vk = key[0];
        else if (key is { Length: 2 or 3 } && key[0] == 'F' && int.TryParse(key.AsSpan(1), out var f) &&
                 f is >= 1 and <= 24 && key == $"F{f}") vk = (uint)(0x6F + f);
        else if (key.Length == 7 && key.StartsWith("NUMPAD", StringComparison.Ordinal) && key[^1] is >= '0' and <= '9')
        {
            vk = (uint)(0x60 + key[^1] - '0');
            key = $"NumPad{key[^1]}";
        }
        else
        {
            (key, vk) = key switch
            {
                "SPACE" => ("Space", 0x20u), "ENTER" or "RETURN" => ("Enter", 0x0Du),
                "BACKSPACE" or "BACK" => ("Backspace", 0x08u), "DELETE" => ("Delete", 0x2Eu),
                "INSERT" => ("Insert", 0x2Du), "HOME" => ("Home", 0x24u), "END" => ("End", 0x23u),
                "PAGEUP" => ("PageUp", 0x21u), "PAGEDOWN" => ("PageDown", 0x22u),
                "LEFT" or "ARROWLEFT" => ("Left", 0x25u), "UP" or "ARROWUP" => ("Up", 0x26u),
                "RIGHT" or "ARROWRIGHT" => ("Right", 0x27u), "DOWN" or "ARROWDOWN" => ("Down", 0x28u),
                "SEMICOLON" => ("Semicolon", 0xBAu), "EQUAL" => ("Equal", 0xBBu),
                "COMMA" => ("Comma", 0xBCu), "MINUS" => ("Minus", 0xBDu), "PERIOD" => ("Period", 0xBEu),
                "SLASH" => ("Slash", 0xBFu), "BACKQUOTE" => ("Backquote", 0xC0u),
                "BRACKETLEFT" => ("BracketLeft", 0xDBu), "BACKSLASH" => ("Backslash", 0xDCu),
                "BRACKETRIGHT" => ("BracketRight", 0xDDu), "QUOTE" => ("Quote", 0xDEu),
                "NUMPADADD" => ("NumPadAdd", 0x6Bu), "NUMPADSUBTRACT" => ("NumPadSubtract", 0x6Du),
                "NUMPADMULTIPLY" => ("NumPadMultiply", 0x6Au), "NUMPADDIVIDE" => ("NumPadDivide", 0x6Fu),
                "NUMPADDECIMAL" => ("NumPadDecimal", 0x6Eu),
                _ => (string.Empty, 0u)
            };
        }

        if (vk == 0 || vk == 0x7B || (vk is < 0x70 or > 0x87 && (mods & (Ctrl | Alt)) == 0)) return false;
        // Leave OS navigation, mode picker, Library search, text editing and TFT chat/combat input alone.
        if ((mods & Alt) != 0 && vk is 0x73 or 0x20 or 0x0D or 0x25 or 0x27) return false;
        if ((mods & (Ctrl | Alt)) == (Ctrl | Alt) && vk == 0x2E) return false;
        if (mods == Ctrl && (vk is (>= 0x31 and <= 0x35) or (>= 0x61 and <= 0x65) or 0x0D or 'A' or 'C' or 'K' or 'V' or 'X' or 'Y' or 'Z')) return false;
        if (mods == (Ctrl | Shift) && vk is 'C' or 'V') return false;

        var canonical = $"{((mods & Ctrl) != 0 ? "Ctrl+" : "")}{((mods & Alt) != 0 ? "Alt+" : "")}{((mods & Shift) != 0 ? "Shift+" : "")}{key}";
        shortcut = new(canonical, mods, vk);
        return true;
    }
}
