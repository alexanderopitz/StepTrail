namespace StepTrail.Models;

/// <summary>User settings, stored in %APPDATA%\StepTrail\settings.json.</summary>
public sealed class AppSettings
{
    public CaptureMode CaptureMode { get; set; } = CaptureMode.Monitor;

    /// <summary>Light, dark or like Windows.</summary>
    public AppTheme Theme { get; set; } = AppTheme.System;

    public MarkerShape MarkerShape { get; set; } = MarkerShape.Circle;
    public string MarkerColor { get; set; } = "#E53935";
    public int MarkerSize { get; set; } = 48;
    public double MarkerThickness { get; set; } = 4;

    /// <summary>Root folder for recordings. Empty = Documents\StepTrail.</summary>
    public string OutputFolder { get; set; } = string.Empty;

    /// <summary>Record keyboard input. Password fields are never recorded.</summary>
    public bool RecordKeyboard { get; set; } = true;

    /// <summary>If possible, highlight the clicked element (UI Automation) instead of just the click point.</summary>
    public bool HighlightElement { get; set; } = true;

    /// <summary>Automatically crop new screenshots to an area around the click point.</summary>
    public bool AutoCrop { get; set; }
    public int AutoCropWidth { get; set; } = 1200;
    public int AutoCropHeight { get; set; } = 750;

    /// <summary>Global shortcut to start/stop recording.</summary>
    public HotkeyGesture HotkeyStartStop { get; set; } = HotkeyGesture.DefaultStartStop;

    /// <summary>Global shortcut to pause/resume.</summary>
    public HotkeyGesture HotkeyPause { get; set; } = HotkeyGesture.DefaultPause;

    /// <summary>Position/size of the main window when last closed (DIP), null = centered.</summary>
    public WindowBounds? MainWindowBounds { get; set; }

    /// <summary>Last folder used for exports and .stepguide files.</summary>
    public string LastExportFolder { get; set; } = string.Empty;

    /// <summary>Recently opened guides (.stepguide file or recording folder), newest first.</summary>
    public List<string> RecentFiles { get; set; } = [];

    /// <summary>Check the GitHub repository for a new version at startup.</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>Version hidden with "Skip this version".</summary>
    public string SkippedUpdateVersion { get; set; } = string.Empty;

    public string GetEffectiveOutputFolder() =>
        string.IsNullOrWhiteSpace(OutputFolder)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "StepTrail")
            : OutputFolder;
}

/// <summary>Window position in device-independent pixels.</summary>
public sealed record WindowBounds(double Left, double Top, double Width, double Height, bool Maximized);
