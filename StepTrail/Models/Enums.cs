namespace StepTrail.Models;

/// <summary>Welche Maustaste hat der Hook gemeldet.</summary>
public enum MouseButtonKind
{
    Left,
    Right,
}

/// <summary>Art eines Schritts in der Anleitung.</summary>
public enum StepKind
{
    LeftClick,
    RightClick,
    DoubleClick,
    /// <summary>Zusammengefasste Tastatureingaben zwischen zwei Klicks.</summary>
    KeyboardInput,
}

/// <summary>Was bei einem Klick aufgenommen wird.</summary>
public enum CaptureMode
{
    /// <summary>Der komplette Monitor, auf dem geklickt wurde.</summary>
    Monitor,
    /// <summary>Nur das Fenster (Top-Level), in das geklickt wurde.</summary>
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

/// <summary>Art einer Bildanmerkung im Editor.</summary>
public enum AnnotationKind
{
    Arrow,
    Rectangle,
    Text,
    /// <summary>Bereich verpixeln (z. B. Namen, Kundendaten).</summary>
    Pixelate,
    /// <summary>Bereich mit Farbe (Standard: schwarz) abdecken.</summary>
    Blackout,
}
