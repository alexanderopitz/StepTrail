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
/// Ein Tastendruck, wie ihn der Low-Level-Tastatur-Hook liefert.
/// Das Zeichen wird bereits im Hook übersetzt (ToUnicodeEx mit dem Layout des Vordergrundfensters),
/// weil der Tastaturzustand später nicht mehr stimmt.
/// </summary>
/// <param name="VirtualKey">Virtueller Tastencode (VK_*).</param>
/// <param name="ScanCode">Hardware-Scancode (für Tastennamen).</param>
/// <param name="IsExtended">Erweiterte Taste (z. B. rechte Strg, Pfeiltasten).</param>
/// <param name="Text">Erzeugtes Zeichen bzw. Steuerzeichen, null bei reinen Funktionstasten.</param>
/// <param name="IsDeadKey">Tottaste (^, ´, `) – das Zeichen kommt erst mit der nächsten Taste.</param>
/// <param name="Modifiers">Gedrückte Umschalt-/Strg-/Alt-/Win-Tasten.</param>
/// <param name="ForegroundWindow">Vordergrundfenster beim Tastendruck.</param>
/// <param name="Timestamp">Lokale Uhrzeit.</param>
public readonly record struct RawKey(
    uint VirtualKey,
    uint ScanCode,
    bool IsExtended,
    string? Text,
    bool IsDeadKey,
    KeyModifiers Modifiers,
    IntPtr ForegroundWindow,
    DateTime Timestamp);
