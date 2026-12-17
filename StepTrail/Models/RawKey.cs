namespace StepTrail.Models;

[Flags]
public enum KeyModifiers
{
    None = 0,
    Shift = 1,
    Ctrl = 2,
    Alt = 4,
    Win = 8,
}

/// <summary>
/// A key press as delivered by the low-level keyboard hook.
/// The character is translated in the hook already (ToUnicodeEx with the foreground window's layout)
/// because the keyboard state is no longer correct later.
/// </summary>
/// <param name="VirtualKey">Virtual key code (VK_*).</param>
/// <param name="ScanCode">Hardware scan code (for key names).</param>
/// <param name="IsExtended">Extended key (e.g. right Ctrl, arrow keys).</param>
/// <param name="Text">Produced character or control character, null for pure function keys.</param>
/// <param name="IsDeadKey">Dead key (^, ´, `) – the character only comes with the next key.</param>
/// <param name="Modifiers">Pressed Shift/Ctrl/Alt/Win keys.</param>
/// <param name="ForegroundWindow">Foreground window at the time of the key press.</param>
/// <param name="Timestamp">Local time.</param>
public readonly record struct RawKey(
    uint VirtualKey,
    uint ScanCode,
    bool IsExtended,
    string? Text,
    bool IsDeadKey,
    KeyModifiers Modifiers,
    IntPtr ForegroundWindow,
    DateTime Timestamp);
