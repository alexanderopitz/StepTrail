namespace StepTrail.Models;

/// <summary>Integer point in image pixels.</summary>
public sealed record PixelPoint(int X, int Y);

/// <summary>Rectangle in physical pixels (image or screen coordinates, see usage).</summary>
public sealed record PixelRect(int X, int Y, int Width, int Height);

/// <summary>
/// The click marker. It is not burned into the original image but stored as data
/// so it can be moved and changed in the editor.
/// Coordinates are image pixels of the screenshot.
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

    /// <summary>Rectangle around an element (image coordinates), slightly enlarged.</summary>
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

/// <summary>A step of the guide as stored in project.json.</summary>
public sealed class StepData
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int Number { get; set; }
    public StepKind Kind { get; set; }
    public DateTime Timestamp { get; set; }

    public string Text { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;

    /// <summary>Original screenshot without marker, relative to the project folder.</summary>
    public string ImageFile { get; set; } = string.Empty;

    /// <summary>Preview image with the marker drawn in, relative to the project folder.</summary>
    public string PreviewFile { get; set; } = string.Empty;

    public int ImageWidth { get; set; }
    public int ImageHeight { get; set; }

    /// <summary>Click point in image pixels.</summary>
    public PixelPoint? ClickPoint { get; set; }

    /// <summary>Captured area in screen pixels (virtual desktop).</summary>
    public PixelRect? ScreenBounds { get; set; }

    public MarkerData? Marker { get; set; }

    public string WindowTitle { get; set; } = string.Empty;
    public string ProcessName { get; set; } = string.Empty;

    /// <summary>Element found via UI Automation (clicked, or focused for input).</summary>
    public UiElementInfo? Element { get; set; }

    /// <summary>Only for <see cref="StepKind.KeyboardInput"/>: the combined input.</summary>
    public List<KeySegment>? KeySegments { get; set; }

    /// <summary>Crop in image pixels; null = whole image. The original stays unchanged.</summary>
    public PixelRect? Crop { get; set; }

    /// <summary>Arrows, rectangles, texts, pixelations – as data so they stay editable.</summary>
    public List<Annotation> Annotations { get; set; } = [];
}

/// <summary>
/// An image annotation in image pixels.
/// Arrow: start = (X, Y), end = (X + Width, Y + Height) – Width/Height may be negative.
/// Text: (X, Y) is the top-left corner, the size follows from text and font size.
/// All others: a normal rectangle.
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

/// <summary>Root object of project.json.</summary>
public sealed class GuideProject
{
    public int FormatVersion { get; set; } = 1;
    public string Title { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public List<StepData> Steps { get; set; } = [];
}
