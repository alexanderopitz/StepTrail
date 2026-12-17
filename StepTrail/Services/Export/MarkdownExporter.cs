using System.Text;
using System.Text.RegularExpressions;

namespace StepTrail.Services.Export;

/// <summary>
/// Markdown-Datei plus Bilderordner daneben („Name_bilder\schritt-01.png“).
/// Relative Links, damit der Ordner samt Datei verschoben oder in ein Git-Repository/Wiki gelegt werden kann.
/// </summary>
public static partial class MarkdownExporter
{
    /// <param name="writePath">Pfad, in den die .md geschrieben wird (ggf. Temp-Datei).</param>
    /// <param name="finalPath">Endgültiger Pfad der .md – bestimmt Name und Ort des Bilderordners.</param>
    public static void Export(ExportGuide guide, string writePath, string finalPath)
    {
        string directory = Path.GetDirectoryName(finalPath)!;
        string imageFolderName = Path.GetFileNameWithoutExtension(finalPath) + "_bilder";
        string imageFolder = Path.Combine(directory, imageFolderName);
        Directory.CreateDirectory(imageFolder);

        // Alte Bilder eines früheren Exports entfernen (nur eigene Namen), damit keine Reste bleiben.
        foreach (string old in Directory.EnumerateFiles(imageFolder, "schritt-*.png"))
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
                string fileName = $"schritt-{step.Number:D2}.png";
                File.WriteAllBytes(Path.Combine(imageFolder, fileName), step.Png);
                // Leerzeichen etc. im Ordnernamen URL-kodieren, sonst brechen Links in vielen Viewern.
                string link = Uri.EscapeDataString(imageFolderName) + "/" + fileName;
                md.Append("![Schritt ").Append(step.Number).Append("](").Append(link).AppendLine(")");
                md.AppendLine();
            }
        }

        File.WriteAllText(writePath, md.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>Zeichen mit Markdown-Bedeutung entschärfen, damit Schritttexte wörtlich erscheinen.</summary>
    private static string Escape(string text) => MarkdownSpecial().Replace(text, @"\$0");

    [GeneratedRegex(@"[\\`*_\[\]<>#|]")]
    private static partial Regex MarkdownSpecial();

    [GeneratedRegex(@"^schritt-\d{2,}\.png$")]
    private static partial Regex OwnImageName();
}
