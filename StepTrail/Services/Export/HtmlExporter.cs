using System.Net;
using System.Text;

namespace StepTrail.Services.Export;

/// <summary>
/// Eine einzige, eigenständige HTML-Datei: Bilder als Base64 eingebettet, keine externen Ressourcen,
/// mit Druck-Stylesheet (A4, Schritte werden nicht über Seiten getrennt).
/// </summary>
public static class HtmlExporter
{
    private const string Css = """
        :root { --accent: #d93025; --muted: #5f6368; --border: #dadce0; }
        * { box-sizing: border-box; }
        body { margin: 0; background: #f1f3f4; color: #202124;
               font: 15px/1.5 "Segoe UI", system-ui, -apple-system, "Helvetica Neue", Arial, sans-serif; }
        main { max-width: 980px; margin: 0 auto; padding: 32px 24px 48px; }
        header { margin-bottom: 28px; }
        h1 { font-size: 28px; line-height: 1.25; margin: 0 0 6px; }
        .meta { color: var(--muted); margin: 0; }
        ol.steps { list-style: none; margin: 0; padding: 0; }
        .step { display: flex; gap: 16px; background: #fff; border: 1px solid var(--border); border-radius: 10px;
                padding: 18px 20px; margin-bottom: 18px; }
        .num { flex: none; width: 32px; height: 32px; border-radius: 50%; background: var(--accent); color: #fff;
               font-weight: 700; display: flex; align-items: center; justify-content: center; }
        .body { flex: 1; min-width: 0; }
        .text { font-weight: 600; font-size: 16px; margin: 4px 0 10px; }
        .notes { color: var(--muted); border-left: 3px solid var(--border); padding: 2px 0 2px 12px; margin: 0 0 12px; }
        .step img { display: block; max-width: 100%; height: auto; border: 1px solid var(--border); border-radius: 6px; }
        footer { color: var(--muted); font-size: 12px; text-align: center; margin-top: 32px; }
        @page { size: A4; margin: 14mm; }
        @media print {
          body { background: #fff; font-size: 11pt; }
          main { max-width: none; padding: 0; }
          .step { break-inside: avoid; page-break-inside: avoid; border: none; border-bottom: 1px solid var(--border);
                  border-radius: 0; padding: 10px 0 14px; }
          .num { -webkit-print-color-adjust: exact; print-color-adjust: exact; }
          .step img { max-height: 150mm; width: auto; }
          footer { display: none; }
        }
        """;

    public static void Export(ExportGuide guide, string path)
    {
        // Zeilenweise in die Datei schreiben – Base64-Bilder können viele MB groß sein.
        using var writer = new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        string title = Encode(guide.Title);

        writer.WriteLine("<!DOCTYPE html>");
        writer.WriteLine("<html lang=\"de\">");
        writer.WriteLine("<head>");
        writer.WriteLine("<meta charset=\"utf-8\">");
        writer.WriteLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        writer.WriteLine("<meta name=\"generator\" content=\"StepTrail\">");
        writer.WriteLine($"<title>{title}</title>");
        writer.WriteLine($"<style>{Css}</style>");
        writer.WriteLine("</head>");
        writer.WriteLine("<body>");
        writer.WriteLine("<main>");
        writer.WriteLine($"<header><h1>{title}</h1><p class=\"meta\">{Encode(guide.MetaText)}</p></header>");
        writer.WriteLine("<ol class=\"steps\">");

        foreach (var step in guide.Steps)
        {
            writer.WriteLine($"<li class=\"step\" id=\"schritt-{step.Number}\">");
            writer.WriteLine($"<div class=\"num\" aria-hidden=\"true\">{step.Number}</div>");
            writer.WriteLine("<div class=\"body\">");
            writer.WriteLine($"<p class=\"text\">{Encode(step.Text)}</p>");
            if (step.Notes.Length > 0)
                writer.WriteLine($"<p class=\"notes\">{EncodeMultiline(step.Notes)}</p>");
            if (step.Png is not null)
            {
                writer.Write($"<img alt=\"Bildschirmfoto zu Schritt {step.Number}\" width=\"{step.ImageWidth}\" height=\"{step.ImageHeight}\" src=\"data:image/png;base64,");
                writer.Write(Convert.ToBase64String(step.Png));
                writer.WriteLine("\">");
            }
            writer.WriteLine("</div>");
            writer.WriteLine("</li>");
        }

        writer.WriteLine("</ol>");
        writer.WriteLine("<footer>Erstellt mit StepTrail</footer>");
        writer.WriteLine("</main>");
        writer.WriteLine("</body>");
        writer.WriteLine("</html>");
    }

    private static string Encode(string text) => WebUtility.HtmlEncode(text);

    private static string EncodeMultiline(string text) =>
        string.Join("<br>", text.Replace("\r\n", "\n").Split('\n').Select(Encode));
}
