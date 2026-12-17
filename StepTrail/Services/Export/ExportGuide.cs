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
    /// <summary>One PNG image per step in a folder.</summary>
    Png,
    /// <summary>One JPEG image per step in a folder.</summary>
    Jpeg,
}

/// <summary>A step ready for export: text + rendered image (PNG) with all annotations.</summary>
public sealed record ExportStep(int Number, string Text, string Notes, byte[]? Png, int ImageWidth, int ImageHeight);

/// <summary>Format-independent content of a guide – all exporters work only with this.</summary>
public sealed record ExportGuide(string Title, DateTime CreatedAt, IReadOnlyList<ExportStep> Steps)
{
    public static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");

    public string DateText => CreatedAt.ToString("MMMM d, yyyy", English);

    public string MetaText => $"Created on {DateText} · {Steps.Count} {(Steps.Count == 1 ? "step" : "steps")}";
}

public static class ExportPreparer
{
    /// <summary>
    /// Images are scaled down to this width for export: sharp enough for print and screen,
    /// but much smaller files than full 4K screenshots.
    /// </summary>
    public const int MaxImageWidth = 1600;

    /// <param name="maxImageWidth">Images wider than this are scaled down; <see cref="int.MaxValue"/> keeps the full resolution.</param>
    public static ExportGuide Prepare(GuideProject project, string folder, IProgress<string>? progress, CancellationToken token,
        int maxImageWidth = MaxImageWidth)
    {
        var steps = new List<ExportStep>(project.Steps.Count);
        for (int i = 0; i < project.Steps.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var step = project.Steps[i];
            progress?.Report($"Preparing step {i + 1} of {project.Steps.Count} …");

            byte[]? png = null;
            int width = 0, height = 0;
            string imagePath = string.IsNullOrEmpty(step.ImageFile) ? string.Empty : PreviewRenderer.FullPath(folder, step.ImageFile);
            if (imagePath.Length > 0 && File.Exists(imagePath))
            {
                using var source = PreviewRenderer.LoadBitmap(imagePath);
                using var rendered = StepImageRenderer.Render(source, step);
                using var scaled = Downscale(rendered, maxImageWidth);
                using var stream = new MemoryStream();
                scaled.Save(stream, ImageFormat.Png);
                png = stream.ToArray();
                (width, height) = (scaled.Width, scaled.Height);
            }

            string text = string.IsNullOrWhiteSpace(step.Text) ? $"Step {i + 1}" : step.Text.Trim();
            steps.Add(new ExportStep(i + 1, text, step.Notes?.Trim() ?? string.Empty, png, width, height));
        }

        string title = string.IsNullOrWhiteSpace(project.Title) ? "Guide" : project.Title.Trim();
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
        attributes.SetWrapMode(WrapMode.TileFlipXY); // no light edges from interpolation
        g.DrawImage(image, new Rectangle(0, 0, maxWidth, height), 0, 0, image.Width, image.Height, GraphicsUnit.Pixel, attributes);
        return result;
    }

    /// <summary>File name from the title, without characters Windows forbids.</summary>
    public static string SafeFileName(string title)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(title.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        if (cleaned.Length > 80) cleaned = cleaned[..80].Trim();
        return cleaned.Length == 0 ? "Guide" : cleaned;
    }
}

/// <summary>Runs an export in the background.</summary>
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
        ExportFormat.Html => "HTML file (*.html)|*.html",
        ExportFormat.Docx => "Word document (*.docx)|*.docx",
        ExportFormat.Pdf => "PDF document (*.pdf)|*.pdf",
        ExportFormat.Markdown => "Markdown (*.md)|*.md",
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    public static string DisplayName(ExportFormat format) => format switch
    {
        ExportFormat.Html => "HTML",
        ExportFormat.Docx => "Word",
        ExportFormat.Pdf => "PDF",
        ExportFormat.Markdown => "Markdown",
        ExportFormat.Png => "PNG images",
        ExportFormat.Jpeg => "JPEG images",
        _ => format.ToString(),
    };

    /// <summary>Image formats write one file per step into a folder instead of a single file.</summary>
    public static bool IsImageFormat(ExportFormat format) => format is ExportFormat.Png or ExportFormat.Jpeg;

    /// <param name="project">A copy – read in the background.</param>
    /// <param name="targetPath">The file to write, or for image formats the folder for the images.</param>
    public static Task ExportAsync(ExportFormat format, GuideProject project, string folder, string targetPath,
        IProgress<string>? progress, CancellationToken token = default) =>
        Task.Run(() =>
        {
            if (IsImageFormat(format))
            {
                // Single images keep the full screenshot resolution.
                var images = ExportPreparer.Prepare(project, folder, progress, token, int.MaxValue);
                progress?.Report($"Writing {DisplayName(format)} …");
                ImageExporter.Export(images, targetPath, format);
                return;
            }

            var guide = ExportPreparer.Prepare(project, folder, progress, token);
            progress?.Report($"Writing {DisplayName(format)} file …");

            // Write to a temp file first so an existing file isn't destroyed on error.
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
