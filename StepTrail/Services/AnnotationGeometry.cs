using StepTrail.Models;

namespace StepTrail.Services;

/// <summary>
/// Geometry shared by the editor (WPF) and the export renderer (GDI+)
/// so both produce exactly the same image.
/// </summary>
public static class AnnotationGeometry
{
    public readonly record struct ArrowShape(
        double StartX, double StartY,
        double LineEndX, double LineEndY,
        double TipX, double TipY,
        double LeftX, double LeftY,
        double RightX, double RightY);

    /// <summary>Line up to the base of the head plus a triangular head.</summary>
    public static ArrowShape Arrow(Annotation a)
    {
        double x1 = a.X, y1 = a.Y, x2 = a.X + a.Width, y2 = a.Y + a.Height;
        double dx = x2 - x1, dy = y2 - y1;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 0.001) return new(x1, y1, x2, y2, x2, y2, x2, y2, x2, y2);

        double ux = dx / length, uy = dy / length;
        double head = Math.Min(length, Math.Max(14, a.Thickness * 4.5));
        double half = head * 0.55;
        double bx = x2 - ux * head, by = y2 - uy * head;
        // Normal (perpendicular to the direction)
        double nx = -uy, ny = ux;
        return new(x1, y1,
            bx + ux, by + uy, // line slightly into the head so no gap appears
            x2, y2,
            bx + nx * half, by + ny * half,
            bx - nx * half, by - ny * half);
    }

    /// <summary>Text box padding relative to the font size.</summary>
    public static double TextPadding(double fontSize) => Math.Round(fontSize * 0.3);

    /// <summary>Normalized rectangle (positive width/height).</summary>
    public static (double X, double Y, double W, double H) Normalize(double x, double y, double w, double h) =>
        (w < 0 ? x + w : x, h < 0 ? y + h : y, Math.Abs(w), Math.Abs(h));

    /// <summary>Clamp the rectangle to the image and round to whole pixels; null if empty.</summary>
    public static PixelRect? ClipToImage(double x, double y, double w, double h, int imageWidth, int imageHeight)
    {
        (x, y, w, h) = Normalize(x, y, w, h);
        int left = Math.Clamp((int)Math.Floor(x), 0, imageWidth);
        int top = Math.Clamp((int)Math.Floor(y), 0, imageHeight);
        int right = Math.Clamp((int)Math.Ceiling(x + w), 0, imageWidth);
        int bottom = Math.Clamp((int)Math.Ceiling(y + h), 0, imageHeight);
        return right - left < 1 || bottom - top < 1 ? null : new PixelRect(left, top, right - left, bottom - top);
    }
}

/// <summary>Pixelation: average per block. Works on a BGRA32 buffer of the area.</summary>
public static class Pixelator
{
    public readonly record struct Block(int X, int Y, int Width, int Height, byte B, byte G, byte R);

    /// <summary>Block size grows with the area but is never small enough for text to stay readable.</summary>
    public static int BlockSize(int width, int height) => Math.Max(10, (int)Math.Round(Math.Max(width, height) / 40.0));

    /// <param name="bgra">Pixels of the area (32 bit, B-G-R-A).</param>
    /// <returns>Blocks relative to the top-left corner of the area.</returns>
    public static List<Block> Compute(byte[] bgra, int stride, int width, int height)
    {
        int size = BlockSize(width, height);
        var blocks = new List<Block>(((width / size) + 1) * ((height / size) + 1));

        for (int by = 0; by < height; by += size)
        {
            int bh = Math.Min(size, height - by);
            for (int bx = 0; bx < width; bx += size)
            {
                int bw = Math.Min(size, width - bx);
                long sb = 0, sg = 0, sr = 0;
                for (int y = by; y < by + bh; y++)
                {
                    int row = y * stride + bx * 4;
                    for (int x = 0; x < bw; x++)
                    {
                        int i = row + x * 4;
                        sb += bgra[i];
                        sg += bgra[i + 1];
                        sr += bgra[i + 2];
                    }
                }
                int n = bw * bh;
                blocks.Add(new Block(bx, by, bw, bh, (byte)(sb / n), (byte)(sg / n), (byte)(sr / n)));
            }
        }
        return blocks;
    }
}

/// <summary>Automatic crop around the click point.</summary>
public static class CropHelper
{
    /// <summary>
    /// Crop area of the requested size, centered on the click point (or the marker),
    /// shifted so it lies inside the image and fully contains the marker.
    /// null if there is no reference point or the crop would be the whole image.
    /// </summary>
    public static PixelRect? AroundClick(StepData step, int width, int height)
    {
        int imgW = step.ImageWidth, imgH = step.ImageHeight;
        if (imgW <= 0 || imgH <= 0) return null;

        double cx, cy;
        if (step.ClickPoint is { } p) (cx, cy) = (p.X, p.Y);
        else if (step.Marker is { } m) (cx, cy) = (m.X + m.Width / 2, m.Y + m.Height / 2);
        else return null;

        double w = Math.Max(width, 100), h = Math.Max(height, 100);
        if (step.Marker is { } marker)
        {
            // The marker must fit completely (with some margin).
            w = Math.Max(w, marker.Width + 80);
            h = Math.Max(h, marker.Height + 80);
        }
        w = Math.Min(w, imgW);
        h = Math.Min(h, imgH);
        if (w >= imgW && h >= imgH) return null;

        double x = Math.Clamp(cx - w / 2, 0, imgW - w);
        double y = Math.Clamp(cy - h / 2, 0, imgH - h);
        return new PixelRect((int)Math.Round(x), (int)Math.Round(y), (int)w, (int)h);
    }
}
