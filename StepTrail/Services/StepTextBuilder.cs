using StepTrail.Models;

namespace StepTrail.Services;

/// <summary>
/// Erzeugt die automatischen Schritttexte, z. B.
/// „Klicke auf die Schaltfläche ‚Speichern‘ im Fenster ‚Editor‘.“ oder
/// „Gib ‚Max Mustermann‘ in das Feld ‚Name‘ ein und drücke Tab.“
/// </summary>
public static class StepTextBuilder
{
    public static string Build(StepData step) => step.Kind == StepKind.KeyboardInput
        ? BuildKeyboard(step.KeySegments ?? [])
        : BuildClick(step);

    // ---------------------------------------------------------------- Klicks

    private static string BuildClick(StepData step)
    {
        var element = step.Element;
        string window = WindowName(step);
        string name = element?.Name ?? string.Empty;

        // Fenstertitel nur anhängen, wenn er etwas Neues sagt.
        string suffix = window.Length > 0 && !string.Equals(window, name, StringComparison.OrdinalIgnoreCase)
            ? $" im Fenster {Q(window)}"
            : string.Empty;

        if (element is null || name.Length == 0)
        {
            // Kein verwertbares Element: Phase-1-Verhalten (Fenster bzw. Klickstelle).
            string where = window.Length > 0 ? $"in das Fenster {Q(window)}" : "auf die markierte Stelle";
            return step.Kind switch
            {
                StepKind.RightClick => $"Klicke mit der rechten Maustaste {where}.",
                StepKind.DoubleClick => $"Doppelklicke {where}.",
                _ => $"Klicke {where}.",
            };
        }

        string type = element.ControlType;
        string target = DescribeElement(type, name);

        return step.Kind switch
        {
            StepKind.RightClick => $"Klicke mit der rechten Maustaste auf {target}{suffix}.",
            StepKind.DoubleClick => $"Doppelklicke auf {target}{suffix}.",
            _ => type switch
            {
                "MenuItem" => $"Wähle den Menüeintrag {Q(name)}{suffix}.",
                "TabItem" => $"Wechsle zur Registerkarte {Q(name)}{suffix}.",
                "Edit" or "Document" => $"Klicke in das Feld {Q(name)}{suffix}.",
                "ListItem" or "TreeItem" or "DataItem" => $"Wähle den Eintrag {Q(name)}{suffix}.",
                "RadioButton" => $"Wähle die Option {Q(name)}{suffix}.",
                "ComboBox" => $"Öffne die Auswahlliste {Q(name)}{suffix}.",
                _ => $"Klicke auf {target}{suffix}.",
            },
        };
    }

    /// <summary>Element als Objekt im Akkusativ, z. B. "die Schaltfläche ‚OK‘".</summary>
    public static string DescribeElement(string controlType, string name) => controlType switch
    {
        "Button" or "SplitButton" => $"die Schaltfläche {Q(name)}",
        "MenuItem" => $"den Menüeintrag {Q(name)}",
        "TabItem" => $"die Registerkarte {Q(name)}",
        "Edit" or "Document" => $"das Feld {Q(name)}",
        "ListItem" or "TreeItem" or "DataItem" => $"den Eintrag {Q(name)}",
        "CheckBox" => $"das Kontrollkästchen {Q(name)}",
        "RadioButton" => $"die Option {Q(name)}",
        "ComboBox" => $"die Auswahlliste {Q(name)}",
        "Hyperlink" => $"den Link {Q(name)}",
        "Image" => $"das Bild {Q(name)}",
        "HeaderItem" => $"die Spaltenüberschrift {Q(name)}",
        _ => Q(name),
    };

    /// <summary>Deutscher Name eines UIA-Steuerelementtyps für die Anzeige.</summary>
    public static string ControlTypeLabel(string controlType) => controlType switch
    {
        "Button" or "SplitButton" => "Schaltfläche",
        "MenuItem" => "Menüeintrag",
        "TabItem" => "Registerkarte",
        "Edit" => "Eingabefeld",
        "Document" => "Dokument",
        "ListItem" or "TreeItem" or "DataItem" => "Eintrag",
        "CheckBox" => "Kontrollkästchen",
        "RadioButton" => "Option",
        "ComboBox" => "Auswahlliste",
        "Hyperlink" => "Link",
        "Image" => "Bild",
        "Text" => "Text",
        "Window" => "Fenster",
        "Pane" => "Bereich",
        _ => controlType,
    };

    // ------------------------------------------------------ Tastatureingaben

    public static string BuildKeyboard(IReadOnlyList<KeySegment> segments)
    {
        var parts = new List<string>();
        bool fieldMentioned = false;

        foreach (var segment in segments)
        {
            switch (segment.Kind)
            {
                case KeySegmentKind.Text:
                    string field = !fieldMentioned && !string.IsNullOrWhiteSpace(segment.FieldName)
                        ? $" in das Feld {Q(segment.FieldName!)}"
                        : string.Empty;
                    fieldMentioned |= field.Length > 0;
                    parts.Add($"gib {Q(ShortenValue(segment.Value ?? string.Empty))}{field} ein");
                    break;

                case KeySegmentKind.Password:
                    parts.Add("gib das Passwort ein");
                    break;

                case KeySegmentKind.Hidden:
                    parts.Add("gib den Text ein");
                    break;

                case KeySegmentKind.Key:
                    string key = segment.Value == "Eingabetaste" ? "die Eingabetaste" : segment.Value ?? string.Empty;
                    parts.Add(segment.Count > 1 ? $"drücke {segment.Count}× {key}" : $"drücke {key}");
                    break;
            }
        }

        if (parts.Count == 0) return "Tastatureingabe.";

        string sentence = parts.Count == 1
            ? parts[0]
            : string.Join(", ", parts.Take(parts.Count - 1)) + " und " + parts[^1];
        return char.ToUpper(sentence[0]) + sentence[1..] + ".";
    }

    // ---------------------------------------------------------------- Helfer

    private static string WindowName(StepData step)
    {
        string title = !string.IsNullOrWhiteSpace(step.WindowTitle) ? step.WindowTitle : step.ProcessName;
        title = title.Trim();
        return title.Length > 60 ? title[..59] + "…" : title;
    }

    private static string ShortenValue(string value)
    {
        value = value.Replace("\r", " ").Replace("\n", " ");
        return value.Length > 120 ? value[..119] + "…" : value;
    }

    /// <summary>Deutsche halbe Anführungszeichen: ‚Text‘.</summary>
    private static string Q(string text) => $"‚{text}‘";
}
