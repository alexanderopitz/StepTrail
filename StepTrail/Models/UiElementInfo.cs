namespace StepTrail.Models;

/// <summary>Element found via UI Automation (clicked or focused).</summary>
public sealed class UiElementInfo
{
    public string Name { get; set; } = string.Empty;

    /// <summary>UIA control type, e.g. "Button", "Edit", "MenuItem".</summary>
    public string ControlType { get; set; } = string.Empty;

    public string AutomationId { get; set; } = string.Empty;
    public string ClassName { get; set; } = string.Empty;

    /// <summary>Bounding rectangle in screen pixels (virtual desktop).</summary>
    public PixelRect? ScreenBounds { get; set; }

    public bool IsPassword { get; set; }
}

public enum KeySegmentKind
{
    /// <summary>Typed text (Value contains it).</summary>
    Text,
    /// <summary>Input into a password field – the content is never stored.</summary>
    Password,
    /// <summary>The field couldn't be checked – content discarded to be safe.</summary>
    Hidden,
    /// <summary>Single key or key combination (Value = display name, e.g. "Ctrl+C").</summary>
    Key,
}

/// <summary>One part of a combined keyboard input.</summary>
public sealed class KeySegment
{
    public KeySegmentKind Kind { get; set; }
    public string? Value { get; set; }
    public int Count { get; set; } = 1;

    /// <summary>Name of the field that was typed into (if known).</summary>
    public string? FieldName { get; set; }
}
