namespace StepTrail.Models;

/// <summary>Per UI Automation ermitteltes Element (angeklickt oder fokussiert).</summary>
public sealed class UiElementInfo
{
    public string Name { get; set; } = string.Empty;

    /// <summary>UIA-Steuerelementtyp, z. B. "Button", "Edit", "MenuItem".</summary>
    public string ControlType { get; set; } = string.Empty;

    public string AutomationId { get; set; } = string.Empty;
    public string ClassName { get; set; } = string.Empty;

    /// <summary>Bounding Rectangle in Bildschirmpixeln (virtueller Desktop).</summary>
    public PixelRect? ScreenBounds { get; set; }

    public bool IsPassword { get; set; }
}

public enum KeySegmentKind
{
    /// <summary>Getippter Text (Value enthält ihn).</summary>
    Text,
    /// <summary>Eingabe in ein Passwortfeld – Inhalt wird nie gespeichert.</summary>
    Password,
    /// <summary>Feld konnte nicht geprüft werden – Inhalt vorsichtshalber verworfen.</summary>
    Hidden,
    /// <summary>Einzelne Taste oder Tastenkombination (Value = Anzeigename, z. B. "Strg+C").</summary>
    Key,
}

/// <summary>Ein Teil einer zusammengefassten Tastatureingabe.</summary>
public sealed class KeySegment
{
    public KeySegmentKind Kind { get; set; }
    public string? Value { get; set; }
    public int Count { get; set; } = 1;

    /// <summary>Name des Feldes, in das getippt wurde (falls bekannt).</summary>
    public string? FieldName { get; set; }
}
