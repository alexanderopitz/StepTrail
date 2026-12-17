using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using StepTrail.Models;

namespace StepTrail.Services;

/// <summary>
/// Erzeugt das fertige Schrittbild aus Originalscreenshot + Daten (Verpixelung, Anmerkungen,
/// Markierung, Zuschnitt). Grundlage für Vorschaubilder und später für alle Exporte.
/// </summary>
public static class StepImageRenderer
{
    public static Bitmap Render(Bitmap source, StepData step)
    {
        var full = new Bitmap(source.Width, source.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(full))
        {
            g.DrawImageUnscaled(source, 0, 0);

            // 1. Schwärzen/Verpixeln zuerst: betrifft den Bildinhalt, Pfeile etc. liegen darüber.
            foreach (var a in step.Annotations)
            {
                if (a.Kind == AnnotationKind.Pixelate) DrawPixelate(g, source, a);
                else if (a.Kind == AnnotationKind.Blackout) DrawBlackout(g, source, a);
            }

            // 2. Übrige Anmerkungen in ihrer Reihenfolge
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            foreach (var a in step.Annotations)
            {
                switch (a.Kind)
                {
                    case AnnotationKind.Rectangle: DrawRectangle(g, a); break;
                    case AnnotationKind.Arrow: DrawArrow(g, a); break;
                    case AnnotationKind.Text: DrawText(g, a); break;
                }
            }

            // 3. Klickmarkierung obenauf
            if (step.Marker is not null)
                MarkerRenderer.Draw(g, step.Marker, step.Kind, step.ClickPoint);
        }

        // 4. Zuschnitt
        var crop = step.Crop is { } c ? AnnotationGeometry.ClipToImage(c.X, c.Y, c.Width, c.Height, full.Width, full.Height) : null;
        if (crop is null || (crop.Width == full.Width && crop.Height == full.Height)) return full;

        using (full)
            return full.Clone(new Rectangle(crop.X, crop.Y, crop.Width, crop.Height), PixelFormat.Format24bppRgb);
    }

    private static void DrawBlackout(Graphics g, Bitmap source, Annotation a)
    {
        var r = AnnotationGeometry.ClipToImage(a.X, a.Y, a.Width, a.Height, source.Width, source.Height);
        if (r is null) return;
        // Deckend, damit nichts durchscheint – Alphawert der Farbe wird bewusst ignoriert.
        var color = Color.FromArgb(255, MarkerRenderer.ParseColor(a.Color, Color.Black));
        using var brush = new SolidBrush(color);
        g.FillRectangle(brush, r.X, r.Y, r.Width, r.Height);
    }

    private static void DrawPixelate(Graphics g, Bitmap source, Annotation a)
    {
        var r = AnnotationGeometry.ClipToImage(a.X, a.Y, a.Width, a.Height, source.Width, source.Height);
        if (r is null) return;

        // Immer aus dem Original rechnen (nicht aus bereits bemaltem Bild).
        var data = source.LockBits(new Rectangle(r.X, r.Y, r.Width, r.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        byte[] buffer;
        try
        {
            buffer = new byte[data.Stride * r.Height];
            Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);
        }
        finally
        {
            source.UnlockBits(data);
        }

        var oldSmoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.None;
        using var brush = new SolidBrush(Color.Black);
        foreach (var b in Pixelator.Compute(buffer, data.Stride, r.Width, r.Height))
        {
            brush.Color = Color.FromArgb(b.R, b.G, b.B);
            g.FillRectangle(brush, r.X + b.X, r.Y + b.Y, b.Width, b.Height);
        }
        g.SmoothingMode = oldSmoothing;
    }

    private static void DrawRectangle(Graphics g, Annotation a)
    {
        var (x, y, w, h) = AnnotationGeometry.Normalize(a.X, a.Y, a.Width, a.Height);
        float t = (float)Math.Max(1, a.Thickness);
        using var halo = new Pen(Color.FromArgb(200, Color.White), t + 3) { LineJoin = LineJoin.Round };
        using var pen = new Pen(MarkerRenderer.ParseColor(a.Color, Color.Red), t) { LineJoin = LineJoin.Round };
        g.DrawRectangle(halo, (float)x, (float)y, (float)w, (float)h);
        g.DrawRectangle(pen, (float)x, (float)y, (float)w, (float)h);
    }

    private static void DrawArrow(Graphics g, Annotation a)
    {
        var s = AnnotationGeometry.Arrow(a);
        var color = MarkerRenderer.ParseColor(a.Color, Color.Red);
        float t = (float)Math.Max(1, a.Thickness);
        var head = new[]
        {
            new PointF((float)s.TipX, (float)s.TipY),
            new PointF((float)s.LeftX, (float)s.LeftY),
            new PointF((float)s.RightX, (float)s.RightY),
        };

        using var halo = new Pen(Color.FromArgb(200, Color.White), t + 3) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLine(halo, (float)s.StartX, (float)s.StartY, (float)s.LineEndX, (float)s.LineEndY);
        g.DrawPolygon(halo, head);

        using var pen = new Pen(color, t) { StartCap = LineCap.Round, EndCap = LineCap.Flat };
        using var brush = new SolidBrush(color);
        g.DrawLine(pen, (float)s.StartX, (float)s.StartY, (float)s.LineEndX, (float)s.LineEndY);
        g.FillPolygon(brush, head);
    }

    private static void DrawText(Graphics g, Annotation a)
    {
        if (string.IsNullOrEmpty(a.Text)) return;
        var color = MarkerRenderer.ParseColor(a.Color, Color.Red);
        float size = (float)Math.Max(6, a.FontSize);
        float pad = (float)AnnotationGeometry.TextPadding(size);

        using var font = new Font("Segoe UI Semibold", size, FontStyle.Regular, GraphicsUnit.Pixel);
        using var format = (StringFormat)StringFormat.GenericTypographic.Clone();
        format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
        var measured = g.MeasureString(a.Text, font, PointF.Empty, format);
        // GenericTypographic misst knapp; Zeilenhöhe wie in WPF (≈ 1,33 × Schriftgröße) verwenden.
        int lines = a.Text.Split('\n').Length;
        float height = Math.Max(measured.Height, lines * size * 1.33f);

        var box = new RectangleF((float)a.X, (float)a.Y, measured.Width + 2 * pad, height + 2 * pad);
        using (var background = new SolidBrush(Color.FromArgb(235, Color.White)))
            g.FillRectangle(background, box);
        using (var border = new Pen(color, Math.Max(2f, size / 14f)))
            g.DrawRectangle(border, box.X, box.Y, box.Width, box.Height);
        using var textBrush = new SolidBrush(color);
        g.DrawString(a.Text, font, textBrush, box.X + pad, box.Y + pad, format);
    }
}
