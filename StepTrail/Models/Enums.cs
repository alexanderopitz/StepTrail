namespace StepTrail.Models;

/// <summary>Which mouse button the hook reported.</summary>
public enum MouseButtonKind
{
    Left,
    Right,
}

/// <summary>Kind of a step in the guide.</summary>
public enum StepKind
{
    LeftClick,
    RightClick,
    DoubleClick,
    /// <summary>Combined keyboard input between two clicks.</summary>
    KeyboardInput,
}

/// <summary>What is captured on a click.</summary>
public enum CaptureMode
{
    /// <summary>The entire monitor that was clicked on.</summary>
    Monitor,
    /// <summary>Only the (top-level) window that was clicked.</summary>
    ActiveWindow,
}

public enum MarkerShape
{
    Circle,
    Rectangle,
}

public enum RecordingState
{
    Idle,
    Recording,
    Paused,
}

/// <summary>Kind of an image annotation in the editor.</summary>
public enum AnnotationKind
{
    Arrow,
    Rectangle,
    Text,
    /// <summary>Pixelate an area (e.g. names, customer data).</summary>
    Pixelate,
    /// <summary>Cover an area with a color (default: black).</summary>
    Blackout,
}

/// <summary>Color scheme of the app.</summary>
public enum AppTheme
{
    /// <summary>Follow the Windows setting "Choose your app mode".</summary>
    System,
    Light,
    Dark,
}
