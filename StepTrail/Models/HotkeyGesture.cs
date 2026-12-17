namespace StepTrail.Models;

/// <summary>Zusatztasten eines globalen Tastenkürzels. Werte entsprechen MOD_* von RegisterHotKey.</summary>
[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 1,
    Ctrl = 2,
    Shift = 4,
    Win = 8,
}

/// <summary>Ein globales Tastenkürzel, z. B. Strg+Umschalt+F9.</summary>
public sealed record HotkeyGesture(HotkeyModifiers Modifiers, uint VirtualKey)
{
    public const uint VK_F1 = 0x70, VK_F9 = 0x78, VK_F10 = 0x79, VK_F24 = 0x87;

    public static HotkeyGesture DefaultStartStop { get; } = new(HotkeyModifiers.Ctrl | HotkeyModifiers.Shift, VK_F9);
    public static HotkeyGesture DefaultPause { get; } = new(HotkeyModifiers.Ctrl | HotkeyModifiers.Shift, VK_F10);

    public bool IsFunctionKey => VirtualKey is >= VK_F1 and <= VK_F24;

    /// <summary>
    /// Sinnvoll als globales Kürzel: Strg, Alt oder Win muss dabei sein – sonst würden normale Eingaben
    /// (z. B. Umschalt+A = „A“) in allen Programmen abgefangen. Ausnahme: Funktionstasten.
    /// </summary>
    public bool IsValid =>
        VirtualKey != 0
        && !Services.KeyNames.IsModifierKey(VirtualKey)
        && ((Modifiers & (HotkeyModifiers.Ctrl | HotkeyModifiers.Alt | HotkeyModifiers.Win)) != 0 || IsFunctionKey);

    /// <summary>Deutsche Anzeige, identisch zum Format der aufgezeichneten Tastenkürzel („Strg+Umschalt+F9“).</summary>
    public string DisplayText => Services.KeyNames.DescribeHotkey(Modifiers, VirtualKey);

    public override string ToString() => DisplayText;
}
