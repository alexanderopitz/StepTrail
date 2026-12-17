using System.Text;
using StepTrail.Models;
using static StepTrail.Interop.NativeMethods;

namespace StepTrail.Services;

/// <summary>Display names for keys and key combinations.</summary>
public static class KeyNames
{
    public const uint VK_BACK = 0x08, VK_TAB = 0x09, VK_RETURN = 0x0D, VK_ESCAPE = 0x1B, VK_SPACE = 0x20;

    /// <summary>Pure modifier keys don't create an entry of their own.</summary>
    public static bool IsModifierKey(uint vk) => vk is
        0x10 or 0x11 or 0x12 or         // Shift, Ctrl, Alt
        0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or // L/R Shift, Ctrl, Alt
        0x5B or 0x5C or                 // Win
        0x14 or 0x90 or 0x91;           // Caps, Num, Scroll Lock

    /// <summary>e.g. "Ctrl+C", "Shift+Tab", "Enter", "F5".</summary>
    public static string Describe(in RawKey key)
    {
        var sb = new StringBuilder();
        if ((key.Modifiers & KeyModifiers.Ctrl) != 0) sb.Append("Ctrl+");
        if ((key.Modifiers & KeyModifiers.Shift) != 0) sb.Append("Shift+");
        if ((key.Modifiers & KeyModifiers.Alt) != 0) sb.Append("Alt+");
        if ((key.Modifiers & KeyModifiers.Win) != 0) sb.Append("Win+");
        sb.Append(BaseName(key));
        return sb.ToString();
    }

    /// <summary>Display of a global shortcut in the same format as <see cref="Describe"/>.</summary>
    public static string DescribeHotkey(HotkeyModifiers modifiers, uint vk)
    {
        if (vk == 0) return "(none)";
        var sb = new StringBuilder();
        if ((modifiers & HotkeyModifiers.Ctrl) != 0) sb.Append("Ctrl+");
        if ((modifiers & HotkeyModifiers.Shift) != 0) sb.Append("Shift+");
        if ((modifiers & HotkeyModifiers.Alt) != 0) sb.Append("Alt+");
        if ((modifiers & HotkeyModifiers.Win) != 0) sb.Append("Win+");
        sb.Append(KnownName(vk) ?? System.Windows.Input.KeyInterop.KeyFromVirtualKey((int)vk).ToString());
        return sb.ToString();
    }

    private static string BaseName(in RawKey key) => KnownName(key.VirtualKey) ?? SystemKeyName(key) ?? $"Key {key.VirtualKey}";

    private static string? KnownName(uint vk)
    {
        return vk switch
        {
            VK_RETURN => "Enter",
            VK_TAB => "Tab",
            VK_ESCAPE => "Esc",
            VK_BACK => "Backspace",
            VK_SPACE => "Space",
            0x2E => "Del",
            0x2D => "Ins",
            0x24 => "Home",
            0x23 => "End",
            0x21 => "Page Up",
            0x22 => "Page Down",
            0x25 => "Left arrow",
            0x26 => "Up arrow",
            0x27 => "Right arrow",
            0x28 => "Down arrow",
            0x2C => "Print Screen",
            0x5D => "Menu key",
            >= 0x70 and <= 0x87 => $"F{vk - 0x6F}",
            >= 'A' and <= 'Z' => ((char)vk).ToString(),
            >= '0' and <= '9' => ((char)vk).ToString(),
            _ => null,
        };
    }

    private static string? SystemKeyName(in RawKey key)
    {
        int lParam = (int)(key.ScanCode << 16) | (key.IsExtended ? 1 << 24 : 0);
        var sb = new StringBuilder(64);
        return GetKeyNameText(lParam, sb, sb.Capacity) > 0 ? sb.ToString() : null;
    }
}
