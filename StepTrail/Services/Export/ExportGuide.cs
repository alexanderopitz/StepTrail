using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using StepTrail.Models;

namespace StepTrail.Services.Export;

public enum ExportFormat
{
    Html,
    Docx,
    Pdf,
    Markdown,
}

/// <summary>Ein Schritt, fertig für den Export: Text + gerendertes Bild (PNG) mit allen Anmerkungen.</summary>
public sealed record ExportStep(int Number, string Text, string Notes, byte[]? Png, int ImageWidth, int ImageHeight);

/// <summary>Formatunabhängiger Inhalt einer Anleitung – alle Exporter arbeiten nur hiermit.</summary>
public sealed record ExportGuide(string Title, DateTime CreatedAt, IReadOnlyList<ExportStep> Steps)
{
    public static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    public string DateText => CreatedAt.ToString("d. MMMM yyyy", German);

    public string MetaText => $"Erstellt am {DateText} · {Steps.Count} {(Steps.Count == 1 ? "Schritt" : "Schritte")}";
}

public static class ExportPreparer
{
    /// <summary>
    /// Bilder werden für den Export auf diese Breite verkleinert: scharf genug für Druck und Bildschirm,
    /// aber deutlich kleinere Dateien als volle 4K-Screenshots.
    /// </summary>
    public const int MaxImageWidth = 1600;

    public static ExportGuide Prepare(GuideProject project, string folder, IProgress<string>? progress, CancellationToken token)
    {
        var steps = new List<ExportStep>(project.Steps.Count);
        for (int i = 0; i < project.Steps.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var step = project.Steps[i];
            progress?.Report($"Bereite Schritt {i + 1} von {project.Steps.Count} vor …");

            byte[]? png = null;
            int width = 0, height = 0;
            string imagePath = string.IsNullOrEmpty(step.ImageFile) ? string.Empty : PreviewRenderer.FullPath(folder, step.ImageFile);
            if (imagePath.Length > 0 && File.Exists(imagePath))
            {
                using var source = PreviewRenderer.LoadBitmap(imagePath);
                using var rendered = StepImageRenderer.Render(source, step);
                using var scaled = Downscale(rendered, MaxImageWidth);
                using var stream = new MemoryStream();
                scaled.Save(stream, ImageFormat.Png);
                png = stream.ToArray();
                (width, height) = (scaled.Width, scaled.Height);
            }

            string text = string.IsNullOrWhiteSpace(step.Text) ? $"Schritt {i + 1}" : step.Text.Trim();
            steps.Add(new ExportStep(i + 1, text, step.Notes?.Trim() ?? string.Empty, png, width, height));
        }

        string title = string.IsNullOrWhiteSpace(project.Title) ? "Anleitung" : project.Title.Trim();
        return new ExportGuide(title, project.CreatedAt, steps);
    }

    private static Bitmap Downscale(Bitmap image, int maxWidth)
    {
        if (image.Width <= maxWidth) return new Bitmap(image);

        int height = Math.Max(1, (int)Math.Round(image.Height * (maxWidth / (double)image.Width)));
        var result = new Bitmap(maxWidth, height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(result);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.SmoothingMode = SmoothingMode.HighQuality;
        using var attributes = new ImageAttributes();
        attributes.SetWrapMode(WrapMode.TileFlipXY); // keine hellen Ränder durch Interpolation
        g.DrawImage(image, new Rectangle(0, 0, maxWidth, height), 0, 0, image.Width, image.Height, GraphicsUnit.Pixel, attributes);
        return result;
    }

    /// <summary>Dateiname aus dem Titel, ohne für Windows verbotene Zeichen.</summary>
    public static string SafeFileName(string title)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(title.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        if (cleaned.Length > 80) cleaned = cleaned[..80].Trim();
        return cleaned.Length == 0 ? "Anleitung" : cleaned;
    }
}

/// <summary>Führt einen Export im Hintergrund aus.</summary>
public static class ExportService
{
    public static string FileExtension(ExportFormat format) => format switch
    {
        ExportFormat.Html => ".html",
        ExportFormat.Docx => ".docx",
        ExportFormat.Pdf => ".pdf",
        ExportFormat.Markdown => ".md",
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    public static string DialogFilter(ExportFormat format) => format switch
    {
        ExportFormat.Html => "HTML-Datei (*.html)|*.html",
        ExportFormat.Docx => "Word-Dokument (*.docx)|*.docx",
        ExportFormat.Pdf => "PDF-Dokument (*.pdf)|*.pdf",
        ExportFormat.Markdown => "Markdown (*.md)|*.md",
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    public static string DisplayName(ExportFormat format) => format switch
    {
        ExportFormat.Html => "HTML",
        ExportFormat.Docx => "Word",
        ExportFormat.Pdf => "PDF",
        ExportFormat.Markdown => "Markdown",
        _ => format.ToString(),
    };

    /// <param name="project">Eine Kopie – wird im Hintergrund gelesen.</param>
    public static Task ExportAsync(ExportFormat format, GuideProject project, string folder, string targetPath,
        IProgress<string>? progress, CancellationToken token = default) =>
        Task.Run(() =>
        {
            var guide = ExportPreparer.Prepare(project, folder, progress, token);
            progress?.Report($"Schreibe {DisplayName(format)}-Datei …");

            // Erst in eine Temp-Datei, damit eine bestehende Datei bei einem Fehler nicht zerstört wird.
            string temp = targetPath + ".tmp";
            try
            {
                switch (format)
                {
                    case ExportFormat.Html: HtmlExporter.Export(guide, temp); break;
                    case ExportFormat.Docx: DocxExporter.Export(guide, temp); break;
                    case ExportFormat.Pdf: PdfExporter.Export(guide, temp); break;
                    case ExportFormat.Markdown: MarkdownExporter.Export(guide, temp, targetPath); break;
                }
                File.Move(temp, targetPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }, token);
}
