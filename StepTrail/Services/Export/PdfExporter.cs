using SkiaSharp;

namespace StepTrail.Services.Export;

/// <summary>
/// PDF (A4 hoch) mit SkiaSharp: echter Text (durchsuchbar, kopierbar), Schrift als Teilmenge eingebettet.
/// Zuerst wird das Layout berechnet (Seitenumbrüche), danach gezeichnet – so ist „Seite X von Y“ bekannt.
/// Ein Schritt wird nie über zwei Seiten getrennt.
/// </summary>
public static class PdfExporter
{
    private const float PageWidth = 595.28f;   // A4 in Punkt
    private const float PageHeight = 841.89f;
    private const float MarginX = 50;
    private const float MarginTop = 54;
    private const float MarginBottom = 64;
    private const float ContentWidth = PageWidth - 2 * MarginX;
    private const float BadgeSize = 22;
    private const float TextIndent = BadgeSize + 10;
    private const float MaxImageHeight = 255; // zwei Schritte mit 16:9-Screenshot passen auf eine Seite

    private static readonly SKColor TextColor = new(0x20, 0x21, 0x24);
    private static readonly SKColor MutedColor = new(0x5F, 0x63, 0x68);
    private static readonly SKColor BorderColor = new(0xDA, 0xDC, 0xE0);
    private static readonly SKColor AccentColor = new(0xD9, 0x30, 0x25);

    private sealed class Fonts : IDisposable
    {
        public readonly SKFont Title, Step, Body, Small, Badge;
        private readonly SKTypeface _regular, _semibold, _bold;

        public Fonts()
        {
            // Segoe UI ist auf jedem Windows vorhanden; Fallback auf die Standardschrift.
            _regular = SKTypeface.FromFamilyName("Segoe UI", SKFontStyleWeight.Normal, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright) ?? SKTypeface.Default;
            _semibold = SKTypeface.FromFamilyName("Segoe UI", SKFontStyleWeight.SemiBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright) ?? _regular;
            _bold = SKTypeface.FromFamilyName("Segoe UI", SKFontStyleWeight.Bold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright) ?? _regular;
            Title = new SKFont(_semibold, 22) { Subpixel = true };
            Step = new SKFont(_semibold, 12) { Subpixel = true };
            Body = new SKFont(_regular, 10.5f) { Subpixel = true };
            Small = new SKFont(_regular, 8.5f) { Subpixel = true };
            Badge = new SKFont(_bold, 10.5f) { Subpixel = true };
        }

        public void Dispose()
        {
            Title.Dispose(); Step.Dispose(); Body.Dispose(); Small.Dispose(); Badge.Dispose();
            _regular.Dispose(); _semibold.Dispose(); _bold.Dispose();
        }
    }

    public static void Export(ExportGuide guide, string path)
    {
        using var fonts = new Fonts();
        var images = new List<SKImage>();
        try
        {
            // ---------- 1. Layout: Zeichenbefehle je Seite sammeln ----------
            var pages = new List<List<Action<SKCanvas>>> { new() };
            float y = MarginTop;
            float bottom = PageHeight - MarginBottom;

            // Kopf
            foreach (string line in Wrap(guide.Title, fonts.Title, ContentWidth))
            {
                y += LineHeight(fonts.Title);
                AddText(pages[^1], line, MarginX, y, fonts.Title, TextColor);
            }
            y += LineHeight(fonts.Body) + 2;
            AddText(pages[^1], guide.MetaText, MarginX, y, fonts.Body, MutedColor);
            y += 12;
            float ruleY = y;
            pages[^1].Add(c => c.DrawLine(MarginX, ruleY, PageWidth - MarginX, ruleY, Stroke(BorderColor, 0.8f)));
            y += 18;

            foreach (var step in guide.Steps)
            {
                var textLines = Wrap(step.Text, fonts.Step, ContentWidth - TextIndent);
                var noteLines = step.Notes.Length > 0 ? Wrap(step.Notes, fonts.Body, ContentWidth - TextIndent - 10) : [];

                SKImage? image = step.Png is null ? null : SKImage.FromEncodedData(step.Png);
                if (image is not null) images.Add(image);
                float imageWidth = 0, imageHeight = 0;
                if (image is not null)
                {
                    float availableWidth = ContentWidth - TextIndent;
                    // 1600 px auf ~463 pt ergeben ~250 dpi – druckt scharf
                    float scale = Math.Min(availableWidth / image.Width, MaxImageHeight / image.Height);
                    imageWidth = image.Width * scale;
                    imageHeight = image.Height * scale;
                }

                float textHeight = Math.Max(BadgeSize, textLines.Count * LineHeight(fonts.Step) + 4);
                float notesHeight = noteLines.Count == 0 ? 0 : noteLines.Count * LineHeight(fonts.Body) + 8;
                float blockHeight = textHeight + notesHeight + (image is null ? 0 : imageHeight + 10) + 22;

                // Passt der Schritt nicht mehr auf die Seite: neue Seite (außer die Seite ist noch leer).
                if (y + blockHeight - 22 > bottom && y > MarginTop + 1) // Abstand nach dem Schritt darf über den Rand
                {
                    pages.Add([]);
                    y = MarginTop;
                }
                var page = pages[^1];

                // Nummer im roten Kreis
                float badgeY = y;
                int number = step.Number;
                page.Add(c =>
                {
                    using var fill = new SKPaint { Color = AccentColor, IsAntialias = true };
                    c.DrawCircle(MarginX + BadgeSize / 2, badgeY + BadgeSize / 2, BadgeSize / 2, fill);
                    using var white = new SKPaint { Color = SKColors.White, IsAntialias = true };
                    float baseline = badgeY + BadgeSize / 2 - (fonts.Badge.Metrics.Ascent + fonts.Badge.Metrics.Descent) / 2;
                    c.DrawText(number.ToString(), MarginX + BadgeSize / 2, baseline, SKTextAlign.Center, fonts.Badge, white);
                });

                // Schritttext (erste Zeile auf Höhe der Nummer)
                float ty = y + BadgeSize / 2 - (fonts.Step.Metrics.Ascent + fonts.Step.Metrics.Descent) / 2;
                foreach (string line in textLines)
                {
                    AddText(page, line, MarginX + TextIndent, ty, fonts.Step, TextColor);
                    ty += LineHeight(fonts.Step);
                }
                y += textHeight;

                // Notizen mit grauem Balken links
                if (noteLines.Count > 0)
                {
                    float barTop = y + 2;
                    float ny = y + 2;
                    foreach (string line in noteLines)
                    {
                        ny += LineHeight(fonts.Body);
                        AddText(page, line, MarginX + TextIndent + 10, ny - 3, fonts.Body, MutedColor);
                    }
                    float barBottom = ny + 1;
                    page.Add(c => c.DrawLine(MarginX + TextIndent + 1.5f, barTop, MarginX + TextIndent + 1.5f, barBottom, Stroke(BorderColor, 2.5f)));
                    y += notesHeight;
                }

                // Bild mit feinem Rahmen
                if (image is not null)
                {
                    y += 4;
                    var rect = SKRect.Create(MarginX + TextIndent, y, imageWidth, imageHeight);
                    var img = image;
                    page.Add(c =>
                    {
                        c.DrawImage(img, rect, new SKSamplingOptions(SKCubicResampler.Mitchell));
                        c.DrawRect(rect, Stroke(BorderColor, 0.75f));
                    });
                    y += imageHeight + 6;
                }

                y += 22;
            }

            // ---------- 2. Zeichnen ----------
            var metadata = new SKDocumentPdfMetadata
            {
                Title = guide.Title,
                Creator = "StepTrail",
                Producer = "StepTrail (SkiaSharp)",
                Creation = DateTime.Now,
                Modified = DateTime.Now,
                RasterDpi = 300,
                EncodingQuality = 101, // > 100 = verlustfrei (Screenshots mit Text)
            };

            using var stream = File.Create(path);
            using var document = SKDocument.CreatePdf(stream, metadata);
            for (int i = 0; i < pages.Count; i++)
            {
                var canvas = document.BeginPage(PageWidth, PageHeight);
                foreach (var draw in pages[i]) draw(canvas);
                DrawFooter(canvas, guide.Title, i + 1, pages.Count, fonts);
                document.EndPage();
            }
            document.Close();
        }
        finally
        {
            foreach (var image in images) image.Dispose();
        }
    }

    private static void DrawFooter(SKCanvas canvas, string title, int page, int pageCount, Fonts fonts)
    {
        float y = PageHeight - 32;
        using var paint = new SKPaint { Color = MutedColor, IsAntialias = true };
        string left = Ellipsize(title, fonts.Small, ContentWidth * 0.7f);
        canvas.DrawText(left, MarginX, y, SKTextAlign.Left, fonts.Small, paint);
        canvas.DrawText($"Seite {page} von {pageCount}", PageWidth - MarginX, y, SKTextAlign.Right, fonts.Small, paint);
    }

    // ------------------------------------------------------------ Helfer

    private static float LineHeight(SKFont font) => font.Spacing;

    private static void AddText(List<Action<SKCanvas>> page, string text, float x, float baseline, SKFont font, SKColor color) =>
        page.Add(c =>
        {
            using var paint = new SKPaint { Color = color, IsAntialias = true };
            c.DrawText(text, x, baseline, SKTextAlign.Left, font, paint);
        });

    private static SKPaint Stroke(SKColor color, float width) =>
        new() { Color = color, Style = SKPaintStyle.Stroke, StrokeWidth = width, IsAntialias = true };

    /// <summary>Zeilenumbruch an Leerzeichen; überlange Wörter werden zeichenweise getrennt.</summary>
    private static List<string> Wrap(string text, SKFont font, float maxWidth)
    {
        var lines = new List<string>();
        foreach (string paragraph in text.Replace("\r\n", "\n").Split('\n'))
        {
            var current = string.Empty;
            foreach (string word in paragraph.Split(' '))
            {
                string candidate = current.Length == 0 ? word : current + " " + word;
                if (font.MeasureText(candidate) <= maxWidth)
                {
                    current = candidate;
                    continue;
                }

                if (current.Length > 0) lines.Add(current);
                current = word;
                while (current.Length > 1 && font.MeasureText(current) > maxWidth)
                {
                    int fit = current.Length - 1;
                    while (fit > 1 && font.MeasureText(current[..fit]) > maxWidth) fit--;
                    lines.Add(current[..fit]);
                    current = current[fit..];
                }
            }
            lines.Add(current);
        }
        return lines;
    }

    private static string Ellipsize(string text, SKFont font, float maxWidth)
    {
        if (font.MeasureText(text) <= maxWidth) return text;
        while (text.Length > 1 && font.MeasureText(text + "…") > maxWidth) text = text[..^1];
        return text + "…";
    }
}
