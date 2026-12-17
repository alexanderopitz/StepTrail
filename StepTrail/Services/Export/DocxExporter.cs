using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;

namespace StepTrail.Services.Export;

/// <summary>
/// Word-Dokument (A4) mit echten Formatvorlagen: Schritte sind „Überschrift 2“ und erscheinen damit im
/// Navigationsbereich und in einem Inhaltsverzeichnis. Kein installiertes Office nötig.
/// </summary>
public static class DocxExporter
{
    private const long EmuPerPixel = 9525;          // bei 96 dpi
    private const long EmuPerCm = 360000;
    private const long MaxImageWidth = 165 * EmuPerCm / 10;  // 16,5 cm (Satzspiegel 17 cm)
    private const long MaxImageHeight = 19 * EmuPerCm;       // ein Schritt passt immer auf eine Seite

    public static void Export(ExportGuide guide, string path)
    {
        using var document = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        document.PackageProperties.Title = XmlSafe(guide.Title);
        document.PackageProperties.Creator = "StepTrail";
        document.PackageProperties.Created = DateTime.Now;

        var main = document.AddMainDocumentPart();
        AddStyles(main);

        var body = new Body();
        main.Document = new Document(body);

        body.Append(StyledParagraph("Title", guide.Title));
        body.Append(StyledParagraph("Meta", guide.MetaText));

        uint drawingId = 1;
        foreach (var step in guide.Steps)
        {
            body.Append(StyledParagraph("Heading2", $"{step.Number}. {step.Text}"));

            if (step.Notes.Length > 0)
                body.Append(MultilineParagraph("Notes", step.Notes));

            if (step.Png is not null)
                body.Append(ImageParagraph(main, step, drawingId++));
        }

        body.Append(SectionProperties(main));
        main.Document.Save();
    }

    // ------------------------------------------------------------ Absätze

    private static Paragraph StyledParagraph(string styleId, string text) =>
        new(new ParagraphProperties(new ParagraphStyleId { Val = styleId }),
            new Run(new Text(XmlSafe(text)) { Space = SpaceProcessingModeValues.Preserve }));

    private static Paragraph MultilineParagraph(string styleId, string text)
    {
        var paragraph = new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = styleId }));
        var run = new Run();
        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0) run.Append(new Break());
            run.Append(new Text(XmlSafe(lines[i])) { Space = SpaceProcessingModeValues.Preserve });
        }
        paragraph.Append(run);
        return paragraph;
    }

    private static Paragraph ImageParagraph(MainDocumentPart main, ExportStep step, uint id)
    {
        var imagePart = main.AddImagePart(ImagePartType.Png);
        using (var stream = new MemoryStream(step.Png!))
            imagePart.FeedData(stream);
        string relationshipId = main.GetIdOfPart(imagePart);

        long cx = step.ImageWidth * EmuPerPixel;
        long cy = step.ImageHeight * EmuPerPixel;
        double scale = Math.Min(1, Math.Min(MaxImageWidth / (double)cx, MaxImageHeight / (double)cy));
        cx = (long)(cx * scale);
        cy = (long)(cy * scale);

        string name = $"Schritt {step.Number}";
        var inline = new DW.Inline(
            new DW.Extent { Cx = cx, Cy = cy },
            new DW.EffectExtent { LeftEdge = 0, TopEdge = 0, RightEdge = 0, BottomEdge = 0 },
            new DW.DocProperties { Id = id, Name = name, Description = $"Bildschirmfoto zu Schritt {step.Number}" },
            new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
            new A.Graphic(
                new A.GraphicData(
                    new PIC.Picture(
                        new PIC.NonVisualPictureProperties(
                            new PIC.NonVisualDrawingProperties { Id = 0, Name = $"schritt-{step.Number}.png" },
                            new PIC.NonVisualPictureDrawingProperties()),
                        new PIC.BlipFill(
                            new A.Blip { Embed = relationshipId },
                            new A.Stretch(new A.FillRectangle())),
                        new PIC.ShapeProperties(
                            new A.Transform2D(
                                new A.Offset { X = 0, Y = 0 },
                                new A.Extents { Cx = cx, Cy = cy }),
                            new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle },
                            // feiner grauer Rahmen, damit helle Screenshots nicht im Weiß verschwimmen
                            new A.Outline(new A.SolidFill(new A.RgbColorModelHex { Val = "DADCE0" })) { Width = 9525 })))
                { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" }))
        {
            DistanceFromTop = 0,
            DistanceFromBottom = 0,
            DistanceFromLeft = 0,
            DistanceFromRight = 0,
        };

        return new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = "Picture" }), new Run(new Drawing(inline)));
    }

    private static SectionProperties SectionProperties(MainDocumentPart main)
    {
        // Fußzeile „Seite X von Y“
        var footerPart = main.AddNewPart<FooterPart>();
        footerPart.Footer = new Footer(
            new Paragraph(
                new ParagraphProperties(new ParagraphStyleId { Val = "Meta" }, new Justification { Val = JustificationValues.Center }),
                new Run(new Text("Seite ") { Space = SpaceProcessingModeValues.Preserve }),
                new SimpleField(new Run(new Text("1"))) { Instruction = " PAGE " },
                new Run(new Text(" von ") { Space = SpaceProcessingModeValues.Preserve }),
                new SimpleField(new Run(new Text("1"))) { Instruction = " NUMPAGES " }));
        footerPart.Footer.Save();

        // A4 hoch, 2 cm Ränder
        return new SectionProperties(
            new FooterReference { Type = HeaderFooterValues.Default, Id = main.GetIdOfPart(footerPart) },
            new PageSize { Width = 11906, Height = 16838 },
            new PageMargin { Top = 1134, Bottom = 1134, Left = 1134, Right = 1134, Header = 567, Footer = 567, Gutter = 0 });
    }

    // ------------------------------------------------------------ Formatvorlagen

    private static void AddStyles(MainDocumentPart main)
    {
        var part = main.AddNewPart<StyleDefinitionsPart>();
        part.Styles = new Styles(
            new DocDefaults(
                new RunPropertiesDefault(new RunPropertiesBaseStyle(
                    new RunFonts { Ascii = "Segoe UI", HighAnsi = "Segoe UI", ComplexScript = "Segoe UI", EastAsia = "Segoe UI" },
                    new FontSize { Val = "21" },
                    new FontSizeComplexScript { Val = "21" },
                    new Languages { Val = "de-DE" })),
                new ParagraphPropertiesDefault(new ParagraphPropertiesBaseStyle(
                    new SpacingBetweenLines { After = "120", Line = "276", LineRule = LineSpacingRuleValues.Auto }))),

            new Style(new StyleName { Val = "Normal" }, new PrimaryStyle())
            { Type = StyleValues.Paragraph, StyleId = "Normal", Default = true },

            new Style(
                new StyleName { Val = "Title" },
                new BasedOn { Val = "Normal" },
                new NextParagraphStyle { Val = "Normal" },
                new UIPriority { Val = 10 },
                new PrimaryStyle(),
                new StyleParagraphProperties(new SpacingBetweenLines { After = "60" }),
                new StyleRunProperties(new Bold(), new Color { Val = "202124" }, new FontSize { Val = "40" }, new FontSizeComplexScript { Val = "40" }))
            { Type = StyleValues.Paragraph, StyleId = "Title" },

            new Style(
                new StyleName { Val = "StepTrail Meta" },
                new BasedOn { Val = "Normal" },
                new StyleParagraphProperties(new SpacingBetweenLines { After = "360" }),
                new StyleRunProperties(new Color { Val = "5F6368" }, new FontSize { Val = "19" }, new FontSizeComplexScript { Val = "19" }))
            { Type = StyleValues.Paragraph, StyleId = "Meta" },

            // Eingebaute „Überschrift 2“ (Name „heading 2“), damit Word sie als Gliederungsebene erkennt.
            new Style(
                new StyleName { Val = "heading 2" },
                new BasedOn { Val = "Normal" },
                new NextParagraphStyle { Val = "Normal" },
                new UIPriority { Val = 9 },
                new PrimaryStyle(),
                new StyleParagraphProperties(
                    new KeepNext(),
                    new KeepLines(),
                    new SpacingBetweenLines { Before = "360", After = "120" },
                    new OutlineLevel { Val = 1 }),
                new StyleRunProperties(new Bold(), new Color { Val = "202124" }, new FontSize { Val = "24" }, new FontSizeComplexScript { Val = "24" }))
            { Type = StyleValues.Paragraph, StyleId = "Heading2" },

            new Style(
                new StyleName { Val = "StepTrail Notiz" },
                new BasedOn { Val = "Normal" },
                new StyleParagraphProperties(
                    new KeepNext(),
                    new ParagraphBorders(new LeftBorder { Val = BorderValues.Single, Size = 12, Space = 8, Color = "DADCE0" }),
                    new Indentation { Left = "284" }),
                new StyleRunProperties(new Color { Val = "5F6368" }))
            { Type = StyleValues.Paragraph, StyleId = "Notes" },

            new Style(
                new StyleName { Val = "StepTrail Bild" },
                new BasedOn { Val = "Normal" },
                new StyleParagraphProperties(new KeepLines(), new SpacingBetweenLines { After = "240" }))
            { Type = StyleValues.Paragraph, StyleId = "Picture" });

        part.Styles.Save();
    }

    /// <summary>Steuerzeichen sind in XML verboten und würden den Export abbrechen.</summary>
    private static string XmlSafe(string text) =>
        new(text.Where(c => c is '\t' or '\n' or '\r' || (c >= 0x20 && c != 0xFFFE && c != 0xFFFF)).ToArray());
}
