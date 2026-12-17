namespace StepTrail.Models;

/// <summary>Benutzereinstellungen, gespeichert unter %APPDATA%\StepTrail\settings.json.</summary>
public sealed class AppSettings
{
    public CaptureMode CaptureMode { get; set; } = CaptureMode.Monitor;

    public MarkerShape MarkerShape { get; set; } = MarkerShape.Circle;
    public string MarkerColor { get; set; } = "#E53935";
    public int MarkerSize { get; set; } = 48;
    public double MarkerThickness { get; set; } = 4;

    /// <summary>Wurzelordner für Aufnahmen. Leer = Dokumente\StepTrail.</summary>
    public string OutputFolder { get; set; } = string.Empty;

    /// <summary>Tastatureingaben aufzeichnen. Passwortfelder werden nie mitgeschrieben.</summary>
    public bool RecordKeyboard { get; set; } = true;

    /// <summary>Wenn möglich das angeklickte Element (UI Automation) statt nur der Klickstelle markieren.</summary>
    public bool HighlightElement { get; set; } = true;

    /// <summary>Neue Screenshots automatisch auf einen Ausschnitt um die Klickstelle zuschneiden.</summary>
    public bool AutoCrop { get; set; }
    public int AutoCropWidth { get; set; } = 1200;
    public int AutoCropHeight { get; set; } = 750;

    /// <summary>Globales Tastenkürzel Aufnahme starten/beenden.</summary>
    public HotkeyGesture HotkeyStartStop { get; set; } = HotkeyGesture.DefaultStartStop;

    /// <summary>Globales Tastenkürzel Pause/Fortsetzen.</summary>
    public HotkeyGesture HotkeyPause { get; set; } = HotkeyGesture.DefaultPause;

    /// <summary>Position/Größe des Hauptfensters beim letzten Schließen (DIP), null = zentriert.</summary>
    public WindowBounds? MainWindowBounds { get; set; }

    /// <summary>Zuletzt benutzter Ordner für Exporte und .stepguide-Dateien.</summary>
    public string LastExportFolder { get; set; } = string.Empty;

    /// <summary>Zuletzt geöffnete Anleitungen (.stepguide-Datei oder Aufnahmeordner), neueste zuerst.</summary>
    public List<string> RecentFiles { get; set; } = [];

    /// <summary>Beim Start im GitHub-Repository nach einer neuen Version suchen.</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>GitHub-Repository „Besitzer/Name“ für Updates. Leer = Standard aus der App.</summary>
    public string UpdateRepository { get; set; } = string.Empty;

    /// <summary>Mit „Diese Version überspringen“ ausgeblendete Version.</summary>
    public string SkippedUpdateVersion { get; set; } = string.Empty;

    public string GetEffectiveOutputFolder() =>
        string.IsNullOrWhiteSpace(OutputFolder)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "StepTrail")
            : OutputFolder;
}

/// <summary>Fensterposition in geräteunabhängigen Pixeln.</summary>
public sealed record WindowBounds(double Left, double Top, double Width, double Height, bool Maximized);
