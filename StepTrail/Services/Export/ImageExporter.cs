using System.Drawing;
using System.Drawing.Imaging;
using System.Text.RegularExpressions;

namespace StepTrail.Services.Export;

/// <summary>
/// One image file per step in a folder ("01 - Click the Save button.png"), with all annotations,
/// for pasting into tickets, chats, slides or wikis.
/// PNG keeps text and lines pixel-sharp; JPEG gives smaller files but slightly blurry text.
/// </summary>
public static partial class ImageExporter
{
    private const long JpegQuality = 90;

    public static void Export(ExportGuide guide, string folder, ExportFormat format)
    {
        bool jpeg = format == ExportFormat.Jpeg;
        string extension = jpeg ? ".jpg" : ".png";
        Directory.CreateDirectory(folder);

        // Remove images of an earlier export of this guide (own names only) so no leftovers remain.
        foreach (string old in Directory.EnumerateFiles(folder))
            if (OwnImageName().IsMatch(Path.GetFileName(old))) File.Delete(old);

        int digits = Math.Max(2, guide.Steps.Count.ToString().Length);
        foreach (var step in guide.Steps)
        {
            if (step.Png is null) continue;

            string name = $"{step.Number.ToString().PadLeft(digits, '0')} - {ShortName(step.Text)}{extension}";
            string path = Path.Combine(folder, name);

            if (!jpeg)
            {
                File.WriteAllBytes(path, step.Png);
                continue;
            }

            using var input = new MemoryStream(step.Png);
            using var image = Image.FromStream(input);
            var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using var parameters = new EncoderParameters(1);
            parameters.Param[0] = new EncoderParameter(Encoder.Quality, JpegQuality);
            image.Save(path, codec, parameters);
        }
    }

    /// <summary>Step text as part of a file name: allowed characters only, not too long.</summary>
    private static string ShortName(string text)
    {
        string name = ExportPreparer.SafeFileName(text.Replace('\r', ' ').Replace('\n', ' '));
        if (name.Length > 60)
        {
            // Cut at a word boundary and mark the cut, instead of ending mid-word.
            int space = name.LastIndexOf(' ', 60);
            name = (space > 30 ? name[..space] : name[..60]).TrimEnd(' ', ',', '.', '–', '—', '-') + "…";
        }
        return name.TrimEnd('.', ' ');
    }

    [GeneratedRegex(@"^\d{2,} - .*\.(png|jpg)$", RegexOptions.IgnoreCase)]
    private static partial Regex OwnImageName();
}
