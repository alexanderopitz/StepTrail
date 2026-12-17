using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using StepTrail.Models;

namespace StepTrail.Services;

/// <summary>Zeichnet die Klickmarkierung (GDI+). Das komplette Schrittbild erzeugt <see cref="StepImageRenderer"/>.</summary>
public static class MarkerRenderer
{
    public static void Draw(Graphics g, MarkerData marker, StepKind kind, PixelPoint? clickPoint)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var color = ParseColor(marker.Color, Color.FromArgb(0xE5, 0x39, 0x35));
        float thickness = (float)Math.Max(1, marker.Thickness);
        var rect = new RectangleF((float)marker.X, (float)marker.Y, (float)marker.Width, (float)marker.Height);

        // Heller Halo sorgt für Kontrast auf dunklen und farbigen Hintergründen.
        using var halo = new Pen(Color.FromArgb(200, Color.White), thickness + 3);
        using var pen = new Pen(color, thickness);

        DrawShape(g, halo, marker.Shape, rect);
        DrawShape(g, pen, marker.Shape, rect);

        if (kind == StepKind.DoubleClick)
        {
            // Doppelklick: zweiter, innerer Ring
            float inset = thickness * 2.5f;
            var inner = RectangleF.Inflate(rect, -inset, -inset);
            if (inner.Width > 2 && inner.Height > 2)
            {
                DrawShape(g, halo, marker.Shape, inner);
                DrawShape(g, pen, marker.Shape, inner);
            }
        }

        if (clickPoint is not null)
        {
            // Kleiner Punkt an der exakten Klickstelle
            float r = Math.Max(3f, thickness * 0.9f);
            using var dot = new SolidBrush(Color.FromArgb(220, color));
            g.FillEllipse(dot, clickPoint.X - r, clickPoint.Y - r, r * 2, r * 2);

            if (kind == StepKind.RightClick)
            {
                // Rechtsklick: kleines "R" neben der Markierung
                using var font = new Font("Segoe UI", Math.Max(9f, thickness * 3f), FontStyle.Bold, GraphicsUnit.Pixel);
                using var textBrush = new SolidBrush(color);
                g.DrawString("R", font, textBrush, rect.Right + 2, rect.Top - 2);
            }
        }
    }

    private static void DrawShape(Graphics g, Pen pen, MarkerShape shape, RectangleF rect)
    {
        if (shape == MarkerShape.Circle)
            g.DrawEllipse(pen, rect);
        else
            g.DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);
    }

    /// <summary>Akzeptiert #RRGGBB und #AARRGGBB.</summary>
    public static Color ParseColor(string? value, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        var hex = value.Trim().TrimStart('#');
        if (!uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint v)) return fallback;

        return hex.Length switch
        {
            6 => Color.FromArgb(255, (int)(v >> 16) & 0xFF, (int)(v >> 8) & 0xFF, (int)v & 0xFF),
            8 => Color.FromArgb((int)(v >> 24) & 0xFF, (int)(v >> 16) & 0xFF, (int)(v >> 8) & 0xFF, (int)v & 0xFF),
            _ => fallback,
        };
    }

    public static bool IsValidColor(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Trim().TrimStart('#') is { Length: 6 or 8 } hex
        && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _);
}
