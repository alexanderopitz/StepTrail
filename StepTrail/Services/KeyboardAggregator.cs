using System.Globalization;
using System.Text;
using StepTrail.Models;

namespace StepTrail.Services;

/// <summary>Ein noch nicht ausgewerteter Teil einer Tastatureingabe.</summary>
internal sealed class KeySegmentDraft
{
    public KeySegmentKind Kind { get; init; }

    /// <summary>Getippte Zeichen (nur Kind = Text). Wird nach der Auswertung geleert.</summary>
    public StringBuilder Text { get; } = new();

    public string KeyName { get; init; } = string.Empty;
    public int Count { get; set; } = 1;

    /// <summary>Fokussiertes Element zu Beginn des Textteils – entscheidet über "Passwort".</summary>
    public Task<UiElementInfo?>? Focus { get; init; }
}

/// <summary>Alle Tastatureingaben zwischen zwei Klicks.</summary>
internal sealed class KeyboardBurst
{
    public required List<KeySegmentDraft> Segments { get; init; }
    public required IntPtr ForegroundWindow { get; init; }
    public required DateTime Timestamp { get; init; }
}

/// <summary>
/// Fasst Tastendrücke zusammen: aufeinanderfolgende Zeichen werden zu einem Textteil,
/// Funktionstasten/Kombinationen zu eigenen Teilen ("drücke Tab"), Wiederholungen werden gezählt.
///
/// Für jeden neuen Textteil wird sofort das fokussierte Element abgefragt. Ist es ein
/// Passwortfeld (UIA IsPassword), wird der Text später verworfen und nur "Passwort eingeben" gespeichert.
/// Läuft im Capture-Task, nicht im Hook.
/// </summary>
internal sealed class KeyboardAggregator(UiAutomationService automation, Func<string, bool> isIgnoredShortcut)
{
    /// <summary>Tottaste -> kombinierendes Zeichen (´ + e = é).</summary>
    private static readonly Dictionary<char, char> CombiningMarks = new()
    {
        ['´'] = '́', ['`'] = '̀', ['^'] = '̂', ['~'] = '̃', ['¨'] = '̈', ['°'] = '̊',
    };

    private readonly List<KeySegmentDraft> _segments = [];
    private IntPtr _foreground;
    private DateTime _timestamp;
    private string? _pendingDeadKey;

    public bool HasContent => _segments.Count > 0;

    public void Add(in RawKey key)
    {
        if (KeyNames.IsModifierKey(key.VirtualKey)) return;

        bool hasCommandModifier = (key.Modifiers & (KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Win)) != 0;
        bool isAltGr = (key.Modifiers & (KeyModifiers.Ctrl | KeyModifiers.Alt)) == (KeyModifiers.Ctrl | KeyModifiers.Alt)
                       && (key.Modifiers & KeyModifiers.Win) == 0;
        bool printable = key.Text is { Length: > 0 } t && !char.IsControl(t[0]);

        if (key.IsDeadKey && (!hasCommandModifier || isAltGr))
        {
            Remember(key);
            _pendingDeadKey = key.Text;
            return;
        }

        if (printable && (!hasCommandModifier || isAltGr))
        {
            Remember(key);
            AppendText(Compose(key.Text!));
            return;
        }

        // Rücktaste korrigiert den laufenden Text, statt als eigener Schritt zu erscheinen.
        if (key.VirtualKey == KeyNames.VK_BACK && key.Modifiers == KeyModifiers.None
            && _segments.LastOrDefault() is { Kind: KeySegmentKind.Text } last && last.Text.Length > 0)
        {
            RemoveLastTextElement(last.Text);
            return;
        }

        string name = KeyNames.Describe(key);
        if (isIgnoredShortcut(name)) return; // eigene Hotkeys (Start/Stopp/Pause)

        Remember(key);
        FlushDeadKey();
        if (_segments.LastOrDefault() is { Kind: KeySegmentKind.Key } previous && previous.KeyName == name)
            previous.Count++;
        else
            _segments.Add(new KeySegmentDraft { Kind = KeySegmentKind.Key, KeyName = name });
    }

    /// <summary>Gibt die gesammelten Eingaben zurück und beginnt von vorn.</summary>
    public KeyboardBurst? TakeBurst()
    {
        FlushDeadKey();
        if (_segments.Count == 0) return null;

        var burst = new KeyboardBurst
        {
            Segments = [.. _segments],
            ForegroundWindow = _foreground,
            Timestamp = _timestamp,
        };
        _segments.Clear();
        _foreground = IntPtr.Zero;
        return burst;
    }

    private void Remember(in RawKey key)
    {
        if (_segments.Count == 0 && _pendingDeadKey is null)
        {
            _foreground = key.ForegroundWindow;
            _timestamp = key.Timestamp;
        }
    }

    private void AppendText(string text)
    {
        if (_segments.LastOrDefault() is not { Kind: KeySegmentKind.Text } segment)
        {
            // Neuer Textteil: jetzt (solange der Fokus noch im Feld ist) das Feld prüfen.
            segment = new KeySegmentDraft { Kind = KeySegmentKind.Text, Focus = automation.GetFocusedElementAsync() };
            _segments.Add(segment);
        }
        segment.Text.Append(text);
    }

    private string Compose(string text)
    {
        if (_pendingDeadKey is not { Length: > 0 } dead) return text;
        _pendingDeadKey = null;

        if (text == " ") return dead; // Tottaste + Leertaste = das Zeichen selbst
        if (CombiningMarks.TryGetValue(dead[0], out char mark))
        {
            string composed = (text + mark).Normalize(NormalizationForm.FormC);
            if (composed.Length == text.Length) return composed;
        }
        return dead + text;
    }

    private void FlushDeadKey()
    {
        if (_pendingDeadKey is { } dead)
        {
            _pendingDeadKey = null;
            AppendText(dead);
        }
    }

    private static void RemoveLastTextElement(StringBuilder sb)
    {
        // Letztes "Textelement" entfernen (Surrogatpaare/Emoji korrekt behandeln).
        var s = sb.ToString();
        var indexes = StringInfo.ParseCombiningCharacters(s);
        sb.Length = indexes.Length > 0 ? indexes[^1] : 0;
    }
}
