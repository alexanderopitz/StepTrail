namespace StepTrail.Models;

/// <summary>Ganzzahliger Punkt in Bildpixeln.</summary>
public sealed record PixelPoint(int X, int Y);

/// <summary>Rechteck in physischen Pixeln (Bild- oder Bildschirmkoordinaten, siehe Verwendung).</summary>
public sealed record PixelRect(int X, int Y, int Width, int Height);

/// <summary>
/// Die Klickmarkierung. Wird nicht in das Originalbild eingebrannt, sondern als Daten gespeichert,
/// damit sie im Editor (Phase 3) verschoben und geändert werden kann.
/// Koordinaten sind Bildpixel des Screenshots.
/// </summary>
public sealed class MarkerData
{
    public MarkerShape Shape { get; set; } = MarkerShape.Circle;
    public string Color { get; set; } = "#E53935";
    public double Thickness { get; set; } = 4;
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }

    /// <summary>Rechteck um ein Element (Bildkoordinaten), leicht vergrößert.</summary>
    public static MarkerData AroundRect(PixelRect rect, string color, double thickness, int padding = 4) => new()
    {
        Shape = MarkerShape.Rectangle,
        Color = color,
        Thickness = thickness,
        X = rect.X - padding,
        Y = rect.Y - padding,
        Width = rect.Width + 2 * padding,
        Height = rect.Height + 2 * padding,
    };

    public static MarkerData AroundPoint(int x, int y, int size, MarkerShape shape, string color, double thickness) => new()
    {
        Shape = shape,
        Color = color,
        Thickness = thickness,
        X = x - size / 2.0,
        Y = y - size / 2.0,
        Width = size,
        Height = size,
    };
}

/// <summary>Ein Schritt der Anleitung, so wie er in project.json steht.</summary>
public sealed class StepData
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int Number { get; set; }
    public StepKind Kind { get; set; }
    public DateTime Timestamp { get; set; }

    public string Text { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;

    /// <summary>Originalscreenshot ohne Markierung, relativ zum Projektordner.</summary>
    public string ImageFile { get; set; } = string.Empty;

    /// <summary>Vorschaubild mit eingezeichneter Markierung, relativ zum Projektordner.</summary>
    public string PreviewFile { get; set; } = string.Empty;

    public int ImageWidth { get; set; }
    public int ImageHeight { get; set; }

    /// <summary>Klickstelle in Bildpixeln.</summary>
    public PixelPoint? ClickPoint { get; set; }

    /// <summary>Aufgenommener Bereich in Bildschirmpixeln (virtueller Desktop).</summary>
    public PixelRect? ScreenBounds { get; set; }

    public MarkerData? Marker { get; set; }

    public string WindowTitle { get; set; } = string.Empty;
    public string ProcessName { get; set; } = string.Empty;

    /// <summary>Per UI Automation ermitteltes Element (angeklickt bzw. bei Eingaben fokussiert).</summary>
    public UiElementInfo? Element { get; set; }

    /// <summary>Nur bei <see cref="StepKind.KeyboardInput"/>: die zusammengefassten Eingaben.</summary>
    public List<KeySegment>? KeySegments { get; set; }

    /// <summary>Zuschnitt in Bildpixeln; null = ganzes Bild. Das Original bleibt unverändert.</summary>
    public PixelRect? Crop { get; set; }

    /// <summary>Pfeile, Rechtecke, Texte, Verpixelungen – als Daten, damit sie editierbar bleiben.</summary>
    public List<Annotation> Annotations { get; set; } = [];
}

/// <summary>
/// Eine Bildanmerkung in Bildpixeln.
/// Pfeil: Start = (X, Y), Ende = (X + Width, Y + Height) – Width/Height dürfen negativ sein.
/// Text: (X, Y) ist die linke obere Ecke, die Größe ergibt sich aus Text und Schriftgröße.
/// Alle anderen: normales Rechteck.
/// </summary>
public sealed class Annotation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public AnnotationKind Kind { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public string Color { get; set; } = "#E53935";
    public double Thickness { get; set; } = 4;
    public string? Text { get; set; }
    public double FontSize { get; set; } = 28;
}

/// <summary>Wurzelobjekt von project.json.</summary>
public sealed class GuideProject
{
    public int FormatVersion { get; set; } = 1;
    public string Title { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public List<StepData> Steps { get; set; } = [];
}
