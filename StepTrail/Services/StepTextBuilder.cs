using StepTrail.Models;

namespace StepTrail.Services;

/// <summary>
/// Produces the automatic step texts, e.g.
/// "Click the “Save” button in the “Editor” window." or
/// "Type “Jane Doe” in the “Name” field and press Tab."
/// </summary>
public static class StepTextBuilder
{
    public static string Build(StepData step) => step.Kind == StepKind.KeyboardInput
        ? BuildKeyboard(step.KeySegments ?? [])
        : BuildClick(step);

    // ---------------------------------------------------------------- Clicks

    private static string BuildClick(StepData step)
    {
        var element = step.Element;
        string window = WindowName(step);
        string name = element?.Name ?? string.Empty;

        // Only append the window title if it adds something new.
        string suffix = window.Length > 0 && !string.Equals(window, name, StringComparison.OrdinalIgnoreCase)
            ? $" in the {Q(window)} window"
            : string.Empty;

        if (element is null || name.Length == 0)
        {
            // No usable element: describe the window or the click point.
            string where = window.Length > 0 ? $"in the {Q(window)} window" : "on the highlighted spot";
            return step.Kind switch
            {
                StepKind.RightClick => $"Right-click {where}.",
                StepKind.DoubleClick => $"Double-click {where}.",
                _ => $"Click {where}.",
            };
        }

        string type = element.ControlType;
        string target = DescribeElement(type, name);

        return step.Kind switch
        {
            StepKind.RightClick => $"Right-click {target}{suffix}.",
            StepKind.DoubleClick => $"Double-click {target}{suffix}.",
            _ => type switch
            {
                "MenuItem" => $"Choose the {Q(name)} menu item{suffix}.",
                "TabItem" => $"Switch to the {Q(name)} tab{suffix}.",
                "Edit" or "Document" => $"Click in the {Q(name)} field{suffix}.",
                "ListItem" or "TreeItem" or "DataItem" => $"Select the {Q(name)} entry{suffix}.",
                "RadioButton" => $"Select the {Q(name)} option{suffix}.",
                "ComboBox" => $"Open the {Q(name)} drop-down list{suffix}.",
                _ => $"Click {target}{suffix}.",
            },
        };
    }

    /// <summary>The element as an object, e.g. "the “OK” button".</summary>
    public static string DescribeElement(string controlType, string name) => controlType switch
    {
        "Button" or "SplitButton" => $"the {Q(name)} button",
        "MenuItem" => $"the {Q(name)} menu item",
        "TabItem" => $"the {Q(name)} tab",
        "Edit" or "Document" => $"the {Q(name)} field",
        "ListItem" or "TreeItem" or "DataItem" => $"the {Q(name)} entry",
        "CheckBox" => $"the {Q(name)} check box",
        "RadioButton" => $"the {Q(name)} option",
        "ComboBox" => $"the {Q(name)} drop-down list",
        "Hyperlink" => $"the {Q(name)} link",
        "Image" => $"the {Q(name)} image",
        "HeaderItem" => $"the {Q(name)} column header",
        _ => Q(name),
    };

    /// <summary>Display name of a UIA control type.</summary>
    public static string ControlTypeLabel(string controlType) => controlType switch
    {
        "Button" or "SplitButton" => "Button",
        "MenuItem" => "Menu item",
        "TabItem" => "Tab",
        "Edit" => "Input field",
        "Document" => "Document",
        "ListItem" or "TreeItem" or "DataItem" => "Entry",
        "CheckBox" => "Check box",
        "RadioButton" => "Option",
        "ComboBox" => "Drop-down list",
        "Hyperlink" => "Link",
        "Image" => "Image",
        "Text" => "Text",
        "Window" => "Window",
        "Pane" => "Pane",
        _ => controlType,
    };

    // ------------------------------------------------------ Keyboard input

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
                        ? $" in the {Q(segment.FieldName!)} field"
                        : string.Empty;
                    fieldMentioned |= field.Length > 0;
                    parts.Add($"type {Q(ShortenValue(segment.Value ?? string.Empty))}{field}");
                    break;

                case KeySegmentKind.Password:
                    parts.Add("enter the password");
                    break;

                case KeySegmentKind.Hidden:
                    parts.Add("enter the text");
                    break;

                case KeySegmentKind.Key:
                    string key = segment.Value ?? string.Empty;
                    parts.Add(segment.Count > 1 ? $"press {key} {segment.Count} times" : $"press {key}");
                    break;
            }
        }

        if (parts.Count == 0) return "Keyboard input.";

        string sentence = parts.Count == 1
            ? parts[0]
            : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1];
        return char.ToUpper(sentence[0]) + sentence[1..] + ".";
    }

    // ---------------------------------------------------------------- Helpers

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

    /// <summary>Typographic double quotes: “Text”.</summary>
    private static string Q(string text) => $"“{text}”";
}
