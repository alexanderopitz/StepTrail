namespace StepTrail.Models;

/// <summary>Modifier keys of a global shortcut. Values match MOD_* of RegisterHotKey.</summary>
[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 1,
    Ctrl = 2,
    Shift = 4,
    Win = 8,
}

/// <summary>A global shortcut, e.g. Ctrl+Shift+F9.</summary>
public sealed record HotkeyGesture(HotkeyModifiers Modifiers, uint VirtualKey)
{
    public const uint VK_F1 = 0x70, VK_F9 = 0x78, VK_F10 = 0x79, VK_F24 = 0x87;

    public static HotkeyGesture DefaultStartStop { get; } = new(HotkeyModifiers.Ctrl | HotkeyModifiers.Shift, VK_F9);
    public static HotkeyGesture DefaultPause { get; } = new(HotkeyModifiers.Ctrl | HotkeyModifiers.Shift, VK_F10);

    public bool IsFunctionKey => VirtualKey is >= VK_F1 and <= VK_F24;

    /// <summary>
    /// Usable as a global shortcut: Ctrl, Alt or Win must be included – otherwise normal input
    /// (e.g. Shift+A = "A") would be intercepted in every program. Exception: function keys.
    /// </summary>
    public bool IsValid =>
        VirtualKey != 0
        && !Services.KeyNames.IsModifierKey(VirtualKey)
        && ((Modifiers & (HotkeyModifiers.Ctrl | HotkeyModifiers.Alt | HotkeyModifiers.Win)) != 0 || IsFunctionKey);

    /// <summary>Display text in the same format as recorded shortcuts ("Ctrl+Shift+F9").</summary>
    public string DisplayText => Services.KeyNames.DescribeHotkey(Modifiers, VirtualKey);

    public override string ToString() => DisplayText;
}
