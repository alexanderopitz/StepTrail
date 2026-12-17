using System.Text;
using System.Text.RegularExpressions;

namespace StepTrail.Services.Export;

/// <summary>
/// Markdown file plus an image folder next to it ("Name_images\step-01.png").
/// Relative links so the folder and file can be moved or put into a Git repository/wiki.
/// </summary>
public static partial class MarkdownExporter
{
    /// <param name="writePath">Path the .md is written to (possibly a temp file).</param>
    /// <param name="finalPath">Final path of the .md – determines the name and location of the image folder.</param>
    public static void Export(ExportGuide guide, string writePath, string finalPath)
    {
        string directory = Path.GetDirectoryName(finalPath)!;
        string imageFolderName = Path.GetFileNameWithoutExtension(finalPath) + "_images";
        string imageFolder = Path.Combine(directory, imageFolderName);
        Directory.CreateDirectory(imageFolder);

        // Remove old images of an earlier export (own names only) so no leftovers remain.
        foreach (string old in Directory.EnumerateFiles(imageFolder, "step-*.png"))
            if (OwnImageName().IsMatch(Path.GetFileName(old))) File.Delete(old);

        var md = new StringBuilder();
        md.Append("# ").AppendLine(Escape(guide.Title));
        md.AppendLine();
        md.Append('_').Append(Escape(guide.MetaText)).AppendLine("_");
        md.AppendLine();

        foreach (var step in guide.Steps)
        {
            md.Append("## ").Append(step.Number).Append(". ").AppendLine(Escape(step.Text));
            md.AppendLine();

            if (step.Notes.Length > 0)
            {
                foreach (string line in step.Notes.Replace("\r\n", "\n").Split('\n'))
                    md.Append("> ").AppendLine(Escape(line));
                md.AppendLine();
            }

            if (step.Png is not null)
            {
                string fileName = $"step-{step.Number:D2}.png";
                File.WriteAllBytes(Path.Combine(imageFolder, fileName), step.Png);
                // URL-encode spaces etc. in the folder name, otherwise links break in many viewers.
                string link = Uri.EscapeDataString(imageFolderName) + "/" + fileName;
                md.Append("![Step ").Append(step.Number).Append("](").Append(link).AppendLine(")");
                md.AppendLine();
            }
        }

        File.WriteAllText(writePath, md.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>Escape characters with a Markdown meaning so step texts appear literally.</summary>
    private static string Escape(string text) => MarkdownSpecial().Replace(text, @"\$0");

    [GeneratedRegex(@"[\\`*_\[\]<>#|]")]
    private static partial Regex MarkdownSpecial();

    [GeneratedRegex(@"^step-\d{2,}\.png$")]
    private static partial Regex OwnImageName();
}
