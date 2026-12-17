using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StepTrail.Models;
using StepTrail.Services;
using StepTrail.Services.Export;

namespace StepTrail.ViewModels;

public sealed record Option<T>(T Value, string Label);

/// <summary>Eintrag der Liste „Zuletzt geöffnet“.</summary>
public sealed record RecentEntry(string Path, string Label, string Detail);

public enum SaveChoice
{
    Save,
    Discard,
    Cancel,
}

/// <summary>
/// ViewModel für Hauptfenster (Editor) und Aufnahme-Overlay.
/// Hält das geöffnete Projekt; jede Änderung läuft über <see cref="Change"/> und ist damit rückgängig machbar.
/// </summary>
public partial class MainViewModel : ObservableObject, IEditorHost
{
    private static readonly JsonSerializerOptions SnapshotJson = new(ProjectStorage.JsonOptions) { WriteIndented = false };

    private readonly RecordingService _recording;
    private readonly SettingsService _settings;
    private readonly ProjectStorage _storage;
    private readonly IDialogService _dialogs;
    private readonly SynchronizationContext _ui;
    private readonly UndoHistory _history = new();
    private readonly PreviewRenderer _renderer = new();

    private GuideProject? _project;
    private string? _packagePath;          // .stepguide, in die beim Speichern zusätzlich gepackt wird
    private bool _isExtractedPackage;      // Arbeitsordner ist eine entpackte Kopie (wird beim Schließen gelöscht)
    private string? _savedSnapshot;
    private int _changeDepth;
    private string? _changeSnapshot;
    private string? _changeMergeKey;
    private IReadOnlyList<StepViewModel> _selectedSteps = [];
    private string? _appendBaseline;       // Stand vor „Weiter aufnehmen“ (für Rückgängig), null = normale Aufnahme

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle), nameof(IsActive), nameof(IsPaused), nameof(PauseButtonText), nameof(OverlayStatusText), nameof(IsEditable), nameof(ShowWelcome))]
    private RecordingState _state;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenFolderCommand))]
    private string? _projectFolder;

    [ObservableProperty]
    private StepViewModel? _selectedStep;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    private bool _isDirty;

    /// <summary>Export läuft – Bearbeiten und Aufnehmen so lange gesperrt.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable))]
    private bool _isBusy;

    // ---- Aufnahme-Einstellungen (Einstellungsfenster) ----
    [ObservableProperty] private CaptureMode _captureMode;
    [ObservableProperty] private MarkerShape _markerShape;
    [ObservableProperty] private string _markerColor;
    [ObservableProperty] private int _markerSize;
    [ObservableProperty] private bool _recordKeyboard;
    [ObservableProperty] private bool _highlightElement;
    [ObservableProperty] private bool _autoCrop;
    [ObservableProperty] private int _autoCropWidth;
    [ObservableProperty] private int _autoCropHeight;
    [ObservableProperty] private double _markerThickness;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartStopHotkeyText))]
    private HotkeyGesture _hotkeyStartStop;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PauseHotkeyText))]
    private HotkeyGesture _hotkeyPause;

    /// <summary>Hinweis im Einstellungsfenster, wenn ein Kürzel nicht übernommen werden konnte.</summary>
    [ObservableProperty]
    private string _hotkeyError = string.Empty;

    [ObservableProperty]
    private string _outputFolder = string.Empty;

    public MainViewModel(RecordingService recording, SettingsService settings, ProjectStorage storage, IDialogService dialogs)
    {
        _recording = recording;
        _settings = settings;
        _storage = storage;
        _dialogs = dialogs;
        _ui = SynchronizationContext.Current
              ?? throw new InvalidOperationException("MainViewModel muss auf dem UI-Thread erstellt werden.");

        var s = settings.Current;
        _captureMode = s.CaptureMode;
        _markerShape = s.MarkerShape;
        _markerColor = s.MarkerColor;
        _markerSize = s.MarkerSize;
        _recordKeyboard = s.RecordKeyboard;
        _highlightElement = s.HighlightElement;
        _autoCrop = s.AutoCrop;
        _autoCropWidth = s.AutoCropWidth;
        _autoCropHeight = s.AutoCropHeight;
        _markerThickness = s.MarkerThickness;
        _hotkeyStartStop = s.HotkeyStartStop is { IsValid: true } h1 ? h1 : HotkeyGesture.DefaultStartStop;
        _hotkeyPause = s.HotkeyPause is { IsValid: true } h2 && h2 != _hotkeyStartStop ? h2 : HotkeyGesture.DefaultPause;
        s.HotkeyStartStop = _hotkeyStartStop;
        s.HotkeyPause = _hotkeyPause;
        _outputFolder = s.GetEffectiveOutputFolder();
        _statusText = $"Bereit. Starte eine Aufnahme mit dem Button oder {StartStopHotkeyText}.";

        Editor = new ImageEditorViewModel(this);
        RefreshRecentFiles();

        // Ereignisse kommen auf Hintergrund-Threads an -> auf den UI-Thread umleiten.
        _recording.StepAdded += (_, step) => _ui.Post(_ => OnStepAdded(step), null);
        _recording.StepUpdated += (_, step) => _ui.Post(_ => OnStepUpdated(step), null);
        _recording.StateChanged += (_, state) => _ui.Post(_ => State = state, null);
        _recording.Error += (_, ex) => _ui.Post(_ => StatusText = $"Fehler bei der Aufnahme: {ex.Message}", null);
        _renderer.ThumbnailReady += (id, image) => _ui.Post(_ => OnThumbnailReady(id, image), null);
    }

    public ImageEditorViewModel Editor { get; }
    public ObservableCollection<StepViewModel> Steps { get; } = [];
    public ObservableCollection<RecentEntry> RecentFiles { get; } = [];
    public bool HasRecentFiles => RecentFiles.Count > 0;

    /// <summary>Startansicht (Aufnahme starten, Zuletzt geöffnet), solange keine Anleitung offen ist.</summary>
    public bool ShowWelcome => !HasProject && IsIdle;

    public bool IsIdle => State == RecordingState.Idle;
    public bool IsActive => State != RecordingState.Idle;
    public bool IsPaused => State == RecordingState.Paused;
    public bool HasProject => _project is not null;
    public bool IsEditable => IsIdle && HasProject && !IsBusy;
    public int StepCount => Steps.Count;
    public string PauseButtonText => IsPaused ? "▶ Fortsetzen" : "❚❚ Pause";
    public string OverlayStatusText => IsPaused ? "Pausiert" : "Aufnahme";
    public string WindowTitle => HasProject ? $"{(IsDirty ? "● " : "")}{GuideTitle} – StepTrail" : "StepTrail";

    public string GuideTitle
    {
        get => _project?.Title ?? string.Empty;
        set
        {
            if (_project is null || value == _project.Title) return;
            var project = _project;
            Change(() => project.Title = value, "title");
        }
    }

    public IReadOnlyList<Option<CaptureMode>> CaptureModeOptions { get; } =
    [
        new(CaptureMode.Monitor, "Ganzer Monitor"),
        new(CaptureMode.ActiveWindow, "Nur angeklicktes Fenster"),
    ];

    public IReadOnlyList<Option<MarkerShape>> MarkerShapeOptions { get; } =
    [
        new(MarkerShape.Circle, "Kreis"),
        new(MarkerShape.Rectangle, "Rechteck"),
    ];

    /// <summary>Das Fenster reagiert darauf (minimieren, Overlay zeigen/verstecken).</summary>
    public event EventHandler? RecordingStarted;
    public event EventHandler? RecordingStopped;

    // ================================================================ IEditorHost

    AppSettings IEditorHost.Settings => _settings.Current;

    public StepData? FindStep(Guid id) => _project?.Steps.FirstOrDefault(s => s.Id == id);

    public void BeginChange()
    {
        if (_project is null) return;
        if (_changeDepth++ == 0) _changeSnapshot = Snapshot();
    }

    public void EndChange(string? mergeKey = null)
    {
        if (_project is null || _changeDepth == 0) return;
        if (mergeKey is not null) _changeMergeKey = mergeKey;
        if (--_changeDepth > 0) return;

        string before = _changeSnapshot!;
        string? key = _changeMergeKey;
        _changeSnapshot = null;
        _changeMergeKey = null;

        string after = Snapshot();
        if (after == before)
        {
            Editor.Invalidate();
            return;
        }

        _history.Record(before, key);
        AfterModelChanged(after);
    }

    public void Change(Action mutate, string? mergeKey = null)
    {
        if (_project is null || !IsIdle) return;
        BeginChange();
        try
        {
            mutate();
        }
        finally
        {
            EndChange(mergeKey);
        }
    }

    private string Snapshot() => _project is null ? string.Empty : JsonSerializer.Serialize(_project, SnapshotJson);

    /// <summary>Anzeige an das (geänderte oder ersetzte) Modell angleichen.</summary>
    private void AfterModelChanged(string? snapshot = null)
    {
        SyncSteps();
        OnPropertyChanged(nameof(GuideTitle));
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(StepCount));
        Editor.Refresh();
        if (_project is not null && ProjectFolder is not null) _renderer.RequestThumbnails(_project, ProjectFolder);
        IsDirty = (snapshot ?? Snapshot()) != _savedSnapshot;
        RefreshCommands();
    }

    /// <summary>Steps-Collection in Reihenfolge und Inhalt an das Modell anpassen, vorhandene ViewModels wiederverwenden.</summary>
    private void SyncSteps()
    {
        if (_project is null || ProjectFolder is null)
        {
            Steps.Clear();
            return;
        }

        var existing = Steps.ToDictionary(s => s.Id);
        var target = new List<StepViewModel>(_project.Steps.Count);
        foreach (var data in _project.Steps)
        {
            if (existing.TryGetValue(data.Id, out var vm))
            {
                if (!ReferenceEquals(vm.Data, data)) vm.Rebind(data);
                else vm.Refresh();
            }
            else
            {
                vm = new StepViewModel(data, ProjectFolder, this);
            }
            target.Add(vm);
        }

        var keep = target.ToHashSet();
        for (int i = Steps.Count - 1; i >= 0; i--)
            if (!keep.Contains(Steps[i])) Steps.RemoveAt(i);

        for (int i = 0; i < target.Count; i++)
        {
            if (i < Steps.Count && ReferenceEquals(Steps[i], target[i])) continue;
            int index = Steps.IndexOf(target[i]);
            if (index >= 0) Steps.Move(index, i);
            else Steps.Insert(i, target[i]);
        }
    }

    private static void Renumber(GuideProject project)
    {
        for (int i = 0; i < project.Steps.Count; i++) project.Steps[i].Number = i + 1;
    }

    private void RefreshCommands()
    {
        foreach (var command in new IRelayCommand[]
                 {
                     StartCommand, TogglePauseCommand, StopCommand, OpenProjectCommand, SaveCommand, UndoCommand, RedoCommand,
                     MoveUpCommand, MoveDownCommand, DeleteStepsCommand, MergeStepsCommand, RegenerateTextCommand,
                     ExportCommand, SavePackageAsCommand, ContinueRecordingCommand, OpenRecentCommand,
                 })
            command.NotifyCanExecuteChanged();
    }

    partial void OnStateChanged(RecordingState value)
    {
        RefreshCommands();
        OnPropertyChanged(nameof(IsEditable));
    }

    partial void OnIsBusyChanged(bool value) => RefreshCommands();

    partial void OnSelectedStepChanged(StepViewModel? value) => Editor.Show(value?.Data);

    /// <summary>Mehrfachauswahl der Liste (aus dem Fenster gesetzt).</summary>
    public void SetSelectedSteps(IEnumerable<StepViewModel> steps)
    {
        _selectedSteps = steps.OrderBy(s => Steps.IndexOf(s)).ToList();
        RefreshCommands();
    }

    // ================================================================ Projekt laden / speichern

    private void LoadProject(GuideProject project, string folder, string? packagePath = null, bool isExtractedPackage = false)
    {
        _project = project;
        _packagePath = packagePath;
        _isExtractedPackage = isExtractedPackage;
        ProjectFolder = folder;
        Renumber(project);
        _history.Clear();
        _savedSnapshot = Snapshot();
        _renderer.Reset(project);
        _selectedSteps = [];

        Steps.Clear();
        foreach (var step in project.Steps)
            Steps.Add(new StepViewModel(step, folder, this));

        OnPropertyChanged(nameof(HasProject));
        OnPropertyChanged(nameof(ShowWelcome));
        OnPropertyChanged(nameof(IsEditable));
        IsDirty = false;
        AfterModelChanged(_savedSnapshot);
        SelectedStep = Steps.FirstOrDefault();
    }

    /// <summary>
    /// Vor dem Schließen/Wechseln: ggf. nachfragen und speichern. false = Vorgang abbrechen.
    /// Danach werden Bilder gelöschter Schritte aufgeräumt.
    /// </summary>
    public bool CloseProject()
    {
        if (_project is null || ProjectFolder is null) return true;

        if (IsDirty)
        {
            switch (_dialogs.AskSaveChanges(GuideTitle))
            {
                case SaveChoice.Cancel:
                    return false;
                case SaveChoice.Save:
                    if (!SaveCore()) return false;
                    break;
            }
        }

        if (_isExtractedPackage) DeleteExtractedFolder(ProjectFolder);
        else DeleteOrphanedImages(ProjectFolder);
        _project = null;
        _packagePath = null;
        _isExtractedPackage = false;
        ProjectFolder = null;
        _history.Clear();
        _renderer.Reset(null);
        Steps.Clear();
        SelectedStep = null;
        IsDirty = false;
        OnPropertyChanged(nameof(HasProject));
        OnPropertyChanged(nameof(ShowWelcome));
        OnPropertyChanged(nameof(IsEditable));
        OnPropertyChanged(nameof(GuideTitle));
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(StepCount));
        RefreshCommands();
        return true;
    }

    /// <summary>
    /// Bilder von gelöschten/zusammengeführten Schritten erst beim Schließen entfernen
    /// (bis dahin braucht „Rückgängig“ sie noch). Maßgeblich ist das gespeicherte project.json.
    /// </summary>
    private void DeleteOrphanedImages(string folder)
    {
        try
        {
            var saved = _storage.Load(folder);
            var referenced = saved.Steps
                .SelectMany(s => new[] { s.ImageFile, s.PreviewFile })
                .Where(f => !string.IsNullOrEmpty(f))
                .Select(f => Path.GetFileName(f))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            string images = Path.Combine(folder, ProjectStorage.ImagesFolderName);
            if (!Directory.Exists(images)) return;

            // Nur eigene Dateien (GUID-Namen) anfassen, niemals fremde Dateien im Ordner.
            var ownFile = new Regex("^[0-9a-f]{32}(_preview)?\\.png(\\.tmp)?$", RegexOptions.IgnoreCase);
            foreach (string file in Directory.EnumerateFiles(images))
            {
                string name = Path.GetFileName(file);
                if (ownFile.IsMatch(name) && !referenced.Contains(name)) File.Delete(file);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Aufräumen nicht mehr benötigter Bilder fehlgeschlagen", ex);
        }
    }

    /// <summary>Entpackte Arbeitskopie einer .stepguide-Datei entfernen – nur innerhalb unseres eigenen Ordners.</summary>
    private static void DeleteExtractedFolder(string folder)
    {
        try
        {
            string root = Path.GetFullPath(PackagesRoot) + Path.DirectorySeparatorChar;
            if (Path.GetFullPath(folder).StartsWith(root, StringComparison.OrdinalIgnoreCase) && Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex)
        {
            Log.Error("Arbeitskopie konnte nicht gelöscht werden", ex);
        }
    }

    /// <summary>Hier werden geöffnete .stepguide-Dateien zum Bearbeiten entpackt.</summary>
    private static string PackagesRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StepTrail", "Packages");

    private bool CanSave() => IsEditable;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Save() => SaveCore();

    private bool SaveCore()
    {
        if (_project is null || ProjectFolder is null) return false;
        try
        {
            _renderer.WritePreviews(_project, ProjectFolder);
            _storage.Save(_project, ProjectFolder);
            if (_packagePath is not null) StepGuidePackage.Pack(_project, ProjectFolder, _packagePath);
            _savedSnapshot = Snapshot();
            IsDirty = false;
            StatusText = $"Gespeichert: {_packagePath ?? Path.Combine(ProjectFolder, ProjectStorage.ProjectFileName)}";
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Speichern fehlgeschlagen", ex);
            _dialogs.ShowError($"Speichern fehlgeschlagen: {ex.Message}");
            return false;
        }
    }

    private bool CanOpenFolder() => !string.IsNullOrEmpty(ProjectFolder) && Directory.Exists(ProjectFolder);

    [RelayCommand(CanExecute = nameof(CanOpenFolder))]
    private void OpenFolder()
    {
        if (ProjectFolder is null) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{ProjectFolder}\"") { UseShellExecute = true });
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private void OpenProject()
    {
        string? file = _dialogs.PickProjectFile(_settings.Current.GetEffectiveOutputFolder());
        if (file is not null) OpenPath(file);
    }

    /// <summary>Öffnet eine .stepguide-Datei, eine project.json oder einen Aufnahmeordner (auch per Kommandozeile).</summary>
    public void OpenPath(string path)
    {
        if (!CanStart() || !CloseProject()) return;

        string? extracted = null;
        try
        {
            if (path.EndsWith(StepGuidePackage.Extension, StringComparison.OrdinalIgnoreCase))
            {
                extracted = Path.Combine(PackagesRoot, $"{DateTime.Now:yyyyMMdd-HHmmss}_{Guid.NewGuid():N}"[..24]);
                StepGuidePackage.Extract(path, extracted);
                LoadProject(_storage.Load(extracted), extracted, packagePath: Path.GetFullPath(path), isExtractedPackage: true);
                AddRecentFile(Path.GetFullPath(path));
                StatusText = $"{StepCount} Schritte geladen aus {path}";
            }
            else
            {
                string folder = Directory.Exists(path) ? path : Path.GetDirectoryName(path)!;
                LoadProject(_storage.Load(folder), folder);
                AddRecentFile(Path.GetFullPath(folder));
                StatusText = $"{StepCount} Schritte geladen aus {folder}";
            }
        }
        catch (Exception ex)
        {
            if (extracted is not null) DeleteExtractedFolder(extracted);
            Log.Error($"Öffnen fehlgeschlagen: {path}", ex);
            _dialogs.ShowError($"Die Anleitung konnte nicht geöffnet werden: {ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void SavePackageAs()
    {
        if (_project is null) return;
        string? target = _dialogs.PickSaveFile(
            "Als StepTrail-Datei speichern",
            "StepTrail-Anleitung (*.stepguide)|*.stepguide",
            ExportPreparer.SafeFileName(GuideTitle) + StepGuidePackage.Extension,
            _packagePath is not null ? Path.GetDirectoryName(_packagePath) : ExportFolder());
        if (target is null) return;

        string? previous = _packagePath;
        _packagePath = target;
        if (SaveCore())
        {
            RememberExportFolder(target);
            AddRecentFile(target);
        }
        else
            _packagePath = previous;
    }

    // ================================================================ Export

    private bool CanExport() => IsEditable && StepCount > 0;

    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportAsync(ExportFormat format)
    {
        if (_project is null || ProjectFolder is null) return;

        string extension = ExportService.FileExtension(format);
        string? target = _dialogs.PickSaveFile(
            $"Als {ExportService.DisplayName(format)} exportieren",
            ExportService.DialogFilter(format),
            ExportPreparer.SafeFileName(GuideTitle) + extension,
            ExportFolder());
        if (target is null) return;
        if (!target.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) target += extension;

        // Kopie exportieren – im Hintergrund darf nichts am offenen Projekt hängen.
        var copy = JsonSerializer.Deserialize<GuideProject>(Snapshot(), SnapshotJson)!;
        IsBusy = true;
        try
        {
            var progress = new Progress<string>(message => StatusText = message);
            await ExportService.ExportAsync(format, copy, ProjectFolder, target, progress);
            RememberExportFolder(target);
            StatusText = $"Exportiert: {target}";
            Log.Info($"Export {format}: {target}");
        }
        catch (Exception ex)
        {
            Log.Error($"Export {format} fehlgeschlagen", ex);
            StatusText = "Export fehlgeschlagen.";
            _dialogs.ShowError($"Der Export ist fehlgeschlagen: {ex.Message}");
            return;
        }
        finally
        {
            IsBusy = false;
        }

        if (_dialogs.Confirm($"Export abgeschlossen:\n{target}\n\nDatei jetzt öffnen?"))
        {
            try
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
            catch (Exception)
            {
                // Kein Programm für diesen Dateityp (häufig bei .md): Ordner mit markierter Datei zeigen.
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{target}\"") { UseShellExecute = true });
            }
        }
    }

    private string ExportFolder()
    {
        string last = _settings.Current.LastExportFolder;
        return !string.IsNullOrEmpty(last) && Directory.Exists(last)
            ? last
            : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }

    private void RememberExportFolder(string file) =>
        SaveSetting(s => s.LastExportFolder = Path.GetDirectoryName(file) ?? string.Empty);

    // ================================================================ Rückgängig / Wiederholen

    private bool CanUndo() => IsEditable && _history.CanUndo;
    private bool CanRedo() => IsEditable && _history.CanRedo;

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        if (RestoreSnapshot(_history.Undo(Snapshot()))) StatusText = "Rückgängig gemacht.";
    }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        if (RestoreSnapshot(_history.Redo(Snapshot()))) StatusText = "Wiederholt.";
    }

    private bool RestoreSnapshot(string? snapshot)
    {
        if (snapshot is null) return false;
        int selectedIndex = SelectedStep is null ? -1 : Steps.IndexOf(SelectedStep);
        _project = JsonSerializer.Deserialize<GuideProject>(snapshot, SnapshotJson);
        AfterModelChanged(snapshot);

        // Fiel der ausgewählte Schritt weg (z. B. angehängte Schritte zurückgenommen): Nachbarn auswählen.
        if (SelectedStep is null && selectedIndex >= 0 && Steps.Count > 0)
            SelectedStep = Steps[Math.Min(selectedIndex, Steps.Count - 1)];
        return true;
    }

    // ================================================================ Schrittliste

    private bool HasSelectedSteps() => IsEditable && _selectedSteps.Count > 0;

    private bool CanMoveUp() => IsEditable && _selectedSteps.Count == 1 && Steps.IndexOf(_selectedSteps[0]) > 0;
    private bool CanMoveDown()
    {
        if (!IsEditable || _selectedSteps.Count != 1) return false;
        int index = Steps.IndexOf(_selectedSteps[0]);
        return index >= 0 && index < Steps.Count - 1;
    }

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveUp() => MoveStep(_selectedSteps[0], Steps.IndexOf(_selectedSteps[0]) - 1);

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveDown() => MoveStep(_selectedSteps[0], Steps.IndexOf(_selectedSteps[0]) + 1);

    /// <summary>Für Drag &amp; Drop und die Pfeil-Buttons.</summary>
    public void MoveStep(StepViewModel step, int newIndex)
    {
        if (_project is null) return;
        var project = _project;
        int oldIndex = project.Steps.FindIndex(s => s.Id == step.Id);
        newIndex = Math.Clamp(newIndex, 0, project.Steps.Count - 1);
        if (oldIndex < 0 || oldIndex == newIndex) return;

        Change(() =>
        {
            var data = project.Steps[oldIndex];
            project.Steps.RemoveAt(oldIndex);
            project.Steps.Insert(newIndex, data);
            Renumber(project);
        });
        SelectedStep = step;
        StatusText = $"Schritt verschoben an Position {newIndex + 1}.";
    }

    [RelayCommand(CanExecute = nameof(HasSelectedSteps))]
    private void DeleteSteps()
    {
        if (_project is null) return;
        var project = _project;
        var ids = _selectedSteps.Select(s => s.Id).ToHashSet();
        int firstIndex = _selectedSteps.Min(s => Steps.IndexOf(s));

        Change(() =>
        {
            project.Steps.RemoveAll(s => ids.Contains(s.Id));
            Renumber(project);
        });

        SelectedStep = Steps.Count == 0 ? null : Steps[Math.Min(firstIndex, Steps.Count - 1)];
        StatusText = ids.Count == 1 ? "Schritt gelöscht (Strg+Z macht es rückgängig)." : $"{ids.Count} Schritte gelöscht (Strg+Z macht es rückgängig).";
    }

    private bool CanMerge() => IsEditable && _selectedSteps.Count >= 2;

    /// <summary>
    /// Führt die ausgewählten Schritte im ersten zusammen: Texte und Notizen werden aneinandergehängt,
    /// Bild und Markierung des ersten Schritts bleiben.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanMerge))]
    private void MergeSteps()
    {
        if (_project is null) return;
        var project = _project;
        var ids = _selectedSteps.Select(s => s.Id).ToList();
        var first = _selectedSteps[0];

        Change(() =>
        {
            var parts = ids.Select(id => project.Steps.First(s => s.Id == id)).ToList();
            var target = parts[0];
            target.Text = string.Join(" ", parts.Select(p => p.Text.Trim()).Where(t => t.Length > 0));
            target.Notes = string.Join(Environment.NewLine + Environment.NewLine,
                parts.Select(p => p.Notes.Trim()).Where(n => n.Length > 0));
            project.Steps.RemoveAll(s => ids.Skip(1).Contains(s.Id));
            Renumber(project);
        });

        SelectedStep = first;
        StatusText = $"{ids.Count} Schritte zusammengeführt.";
    }

    /// <summary>Schritttext aus den Aufnahmedaten neu erzeugen (verwirft eigene Formulierungen).</summary>
    [RelayCommand(CanExecute = nameof(HasSelectedSteps))]
    private void RegenerateText()
    {
        var targets = _selectedSteps.Select(s => s.Data).ToList();
        Change(() =>
        {
            foreach (var step in targets) step.Text = StepTextBuilder.Build(step);
        });
    }

    private void OnThumbnailReady(Guid id, BitmapSource image) =>
        Steps.FirstOrDefault(s => s.Id == id)?.SetThumbnail(image);

    // ================================================================ Aufnahme

    private bool CanStart() => IsIdle && !IsBusy;
    private bool CanPauseOrStop() => IsActive;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private void Start()
    {
        if (!CloseProject()) return;

        try
        {
            Steps.Clear();
            OnPropertyChanged(nameof(StepCount));
            _recording.Start();
            ProjectFolder = _recording.CurrentFolder;
            StatusText = "Aufnahme läuft … jeder Klick wird zu einem Schritt.";
            RecordingStarted?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            StatusText = $"Aufnahme konnte nicht gestartet werden: {ex.Message}";
            _dialogs.ShowError(StatusText);
        }
    }

    [RelayCommand(CanExecute = nameof(CanPauseOrStop))]
    private void TogglePause()
    {
        if (State == RecordingState.Recording)
        {
            _recording.Pause();
            StatusText = "Aufnahme pausiert.";
        }
        else if (State == RecordingState.Paused)
        {
            _recording.Resume();
            StatusText = "Aufnahme läuft …";
        }
    }

    [RelayCommand(CanExecute = nameof(CanPauseOrStop))]
    private async Task StopAsync()
    {
        try
        {
            StatusText = "Aufnahme wird abgeschlossen …";
            var result = await _recording.StopAsync();
            if (result is not null)
            {
                State = RecordingState.Idle; // Ereignis kommt sonst erst später über den UI-Thread
                if (_appendBaseline is not null)
                {
                    FinishAppend(result.Project, _appendBaseline);
                }
                else
                {
                    LoadProject(result.Project, result.Folder);
                    AddRecentFile(result.Folder);
                    StatusText = $"{result.Project.Steps.Count} Schritte gespeichert in {result.Folder}";
                }
            }
        }
        catch (Exception ex)
        {
            StatusText = $"Fehler beim Speichern: {ex.Message}";
            _dialogs.ShowError(StatusText);
        }
        finally
        {
            _appendBaseline = null;
            RecordingStopped?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// „Weiter aufnehmen“: neue Schritte an die geöffnete Anleitung anhängen.
    /// Ungespeicherte Änderungen werden vorher gespeichert, weil die Aufnahme project.json fortlaufend schreibt.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private void ContinueRecording()
    {
        if (_project is null || ProjectFolder is null) return;
        if (IsDirty && !SaveCore()) return;

        string baseline = Snapshot();
        try
        {
            // Der Aufnahme-Service arbeitet im Hintergrund – er bekommt eine eigene Kopie.
            var copy = JsonSerializer.Deserialize<GuideProject>(baseline, SnapshotJson)!;
            _appendBaseline = baseline;
            _recording.Start(copy, ProjectFolder);
            StatusText = $"Aufnahme läuft … neue Schritte werden ab Nummer {StepCount + 1} angehängt.";
            RecordingStarted?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _appendBaseline = null;
            StatusText = $"Aufnahme konnte nicht gestartet werden: {ex.Message}";
            _dialogs.ShowError(StatusText);
        }
    }

    /// <summary>Ergebnis von „Weiter aufnehmen“ übernehmen – als eine rückgängig machbare Änderung.</summary>
    private void FinishAppend(GuideProject project, string baseline)
    {
        int before = _project?.Steps.Count ?? 0;
        _project = project;
        Renumber(project);

        // Während der Aufnahme hinzugefügte Einträge sind reine Anzeige-ViewModels – durch bearbeitbare ersetzen.
        for (int i = Steps.Count - 1; i >= 0; i--)
            if (!Steps[i].IsEditable) Steps.RemoveAt(i);

        int added = project.Steps.Count - before;
        if (added > 0) _history.Record(baseline, null);
        // Aufnahmeordner: project.json ist bereits geschrieben. Eine .stepguide-Datei muss noch neu gepackt werden.
        if (_packagePath is null) _savedSnapshot = Snapshot();
        AfterModelChanged();

        if (added > 0) SelectedStep = Steps[before];
        StatusText = added switch
        {
            0 => "Keine neuen Schritte aufgenommen.",
            1 => "1 Schritt angehängt (Strg+Z macht es rückgängig).",
            _ => $"{added} Schritte angehängt (Strg+Z macht es rückgängig).",
        } + (_packagePath is not null && added > 0 ? " Zum Übernehmen in die .stepguide-Datei bitte speichern." : "");
    }

    /// <summary>Für den globalen Hotkey Start/Stopp.</summary>
    public async Task ToggleStartStopAsync()
    {
        if (IsIdle) Start();
        else await StopAsync();
    }

    private void OnStepAdded(StepData step)
    {
        if (ProjectFolder is null || IsIdle) return;
        var vm = new StepViewModel(step, ProjectFolder, host: null);
        Steps.Add(vm);
        SelectedStep = vm;
        OnPropertyChanged(nameof(StepCount));
    }

    private void OnStepUpdated(StepData step)
    {
        var vm = Steps.FirstOrDefault(s => s.Id == step.Id);
        vm?.Refresh();
        vm?.ReloadThumbnailFromDisk();
    }

    // ================================================================ Einstellungen sofort speichern

    partial void OnCaptureModeChanged(CaptureMode value) => SaveSetting(s => s.CaptureMode = value);
    partial void OnMarkerShapeChanged(MarkerShape value) => SaveSetting(s => s.MarkerShape = value);
    partial void OnRecordKeyboardChanged(bool value) => SaveSetting(s => s.RecordKeyboard = value);
    partial void OnHighlightElementChanged(bool value) => SaveSetting(s => s.HighlightElement = value);
    partial void OnMarkerSizeChanged(int value) => SaveSetting(s => s.MarkerSize = Math.Clamp(value, 16, 200));
    partial void OnAutoCropChanged(bool value) => SaveSetting(s => s.AutoCrop = value);
    partial void OnAutoCropWidthChanged(int value) => SaveSetting(s => s.AutoCropWidth = Math.Clamp(value, 200, 8000));
    partial void OnAutoCropHeightChanged(int value) => SaveSetting(s => s.AutoCropHeight = Math.Clamp(value, 150, 8000));

    partial void OnMarkerColorChanged(string value)
    {
        if (MarkerRenderer.IsValidColor(value))
            SaveSetting(s => s.MarkerColor = "#" + value.Trim().TrimStart('#').ToUpperInvariant());
    }

    private void SaveSetting(Action<AppSettings> apply)
    {
        apply(_settings.Current);
        _settings.Save();
    }

    partial void OnMarkerThicknessChanged(double value) => SaveSetting(s => s.MarkerThickness = Math.Clamp(Math.Round(value), 1, 20));

    // ================================================================ Tastenkürzel

    public string StartStopHotkeyText => HotkeyStartStop.DisplayText;
    public string PauseHotkeyText => HotkeyPause.DisplayText;

    partial void OnHotkeyStartStopChanged(HotkeyGesture value) => ApplyHotkeys();
    partial void OnHotkeyPauseChanged(HotkeyGesture value) => ApplyHotkeys();

    private void ApplyHotkeys()
    {
        if (HotkeyStartStop == HotkeyPause)
        {
            HotkeyError = $"{HotkeyStartStop.DisplayText} ist doppelt vergeben – bitte zwei verschiedene Kürzel wählen.";
            return;
        }
        HotkeyError = string.Empty;
        SaveSetting(s =>
        {
            s.HotkeyStartStop = HotkeyStartStop;
            s.HotkeyPause = HotkeyPause;
        });
    }

    [RelayCommand]
    private void RestoreDefaultHotkeys()
    {
        HotkeyStartStop = HotkeyGesture.DefaultStartStop;
        HotkeyPause = HotkeyGesture.DefaultPause;
    }

    // ================================================================ Updates (GitHub Releases)

    /// <summary>Das Fenster schließt sich daraufhin ohne weitere Rückfrage (Update wird installiert).</summary>
    public event EventHandler? ShutdownRequested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate), nameof(UpdateBannerText))]
    [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand), nameof(SkipUpdateCommand), nameof(DismissUpdateCommand), nameof(OpenReleasePageCommand))]
    private UpdateInfo? _availableUpdate;

    /// <summary>Ergebnis der letzten Prüfung bzw. Download-Fortschritt (Einstellungen → Updates).</summary>
    [ObservableProperty]
    private string _updateStatus = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand), nameof(InstallUpdateCommand))]
    private bool _isUpdating;

    public bool HasUpdate => AvailableUpdate is not null;

    public string UpdateBannerText => AvailableUpdate is { } u
        ? $"StepTrail {u.Version} ist verfügbar (installiert: {AppVersion})."
        : string.Empty;

    public bool CheckForUpdatesOnStartup
    {
        get => _settings.Current.CheckForUpdates;
        set
        {
            if (value == _settings.Current.CheckForUpdates) return;
            SaveSetting(s => s.CheckForUpdates = value);
            OnPropertyChanged();
        }
    }

    /// <summary>Eingabefeld in den Einstellungen; leer = Standard aus der App.</summary>
    public string UpdateRepository
    {
        get => string.IsNullOrEmpty(_settings.Current.UpdateRepository) ? UpdateService.DefaultRepository : _settings.Current.UpdateRepository;
        set
        {
            string text = value?.Trim() ?? string.Empty;
            if (text.Length == 0 || text == UpdateService.DefaultRepository)
            {
                SaveSetting(s => s.UpdateRepository = string.Empty);
                UpdateStatus = string.Empty;
            }
            else if (UpdateService.NormalizeRepository(text) is { } repo)
            {
                SaveSetting(s => s.UpdateRepository = repo);
                UpdateStatus = string.Empty;
            }
            else
            {
                UpdateStatus = "Bitte als „Besitzer/Name“ angeben, z. B. „meinname/StepTrail“.";
            }
            OnPropertyChanged();
        }
    }

    private string? EffectiveUpdateRepository =>
        UpdateService.NormalizeRepository(_settings.Current.UpdateRepository)
        ?? UpdateService.NormalizeRepository(UpdateService.DefaultRepository);

    /// <summary>Beim Programmstart, still: Fehler (offline, kein Release …) landen nur im Protokoll.</summary>
    public async Task CheckForUpdatesOnStartupAsync()
    {
        if (!_settings.Current.CheckForUpdates || EffectiveUpdateRepository is not { } repo) return;
        try
        {
            var update = await UpdateService.CheckAsync(repo);
            if (update is not null && update.Version.ToString() != _settings.Current.SkippedUpdateVersion)
            {
                AvailableUpdate = update;
                Log.Info($"Update verfügbar: {update.Version} ({update.DownloadUrl})");
            }
        }
        catch (Exception ex)
        {
            Log.Error("Update-Prüfung beim Start fehlgeschlagen", ex);
        }
    }

    private bool CanCheckForUpdates() => !IsUpdating;

    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    private async Task CheckForUpdatesAsync()
    {
        if (EffectiveUpdateRepository is not { } repo)
        {
            UpdateStatus = "Bitte zuerst das GitHub-Repository eintragen.";
            return;
        }

        IsUpdating = true;
        UpdateStatus = "Suche nach Updates …";
        try
        {
            var update = await UpdateService.CheckAsync(repo);
            AvailableUpdate = update; // auch eine übersprungene Version wieder anbieten – hier wurde ausdrücklich gefragt
            UpdateStatus = update is null
                ? $"StepTrail {AppVersion} ist aktuell."
                : $"Version {update.Version} ist verfügbar.";
        }
        catch (Exception ex)
        {
            Log.Error("Update-Prüfung fehlgeschlagen", ex);
            UpdateStatus = ex is HttpRequestException or TaskCanceledException
                ? "GitHub ist nicht erreichbar. Bitte die Internetverbindung prüfen."
                : ex.Message;
        }
        finally
        {
            IsUpdating = false;
        }
    }

    private bool CanInstallUpdate() => HasUpdate && !IsUpdating;

    [RelayCommand(CanExecute = nameof(CanInstallUpdate))]
    private async Task InstallUpdateAsync()
    {
        if (AvailableUpdate is not { } update) return;
        if (!IsIdle)
        {
            _dialogs.ShowError("Bitte zuerst die laufende Aufnahme beenden.");
            return;
        }
        if (!_dialogs.Confirm($"StepTrail {update.Version} jetzt herunterladen und installieren?\n\n" +
                              "StepTrail wird dafür kurz beendet und danach automatisch neu gestartet."))
            return;

        // Offene Anleitung schließen (fragt ggf. nach dem Speichern) – danach darf nichts mehr verloren gehen.
        if (!CloseProject()) return;

        IsUpdating = true;
        IsBusy = true;
        try
        {
            var progress = new Progress<double>(p =>
                StatusText = UpdateStatus = $"Update wird heruntergeladen … {p:P0}");
            string setup = await UpdateService.DownloadAsync(update, progress);
            Log.Info($"Update {update.Version} heruntergeladen, Setup wird gestartet: {setup}");
            StatusText = UpdateStatus = "Update wird installiert – StepTrail startet gleich neu …";
            UpdateService.LaunchInstaller(setup);
            ShutdownRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            Log.Error("Update fehlgeschlagen", ex);
            StatusText = UpdateStatus = "Update fehlgeschlagen.";
            _dialogs.ShowError(ex is System.ComponentModel.Win32Exception { NativeErrorCode: 1223 }
                ? "Die Installation wurde abgebrochen."
                : $"Das Update ist fehlgeschlagen: {ex.Message}");
        }
        finally
        {
            IsUpdating = false;
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(HasUpdate))]
    private void SkipUpdate()
    {
        if (AvailableUpdate is { } update) SaveSetting(s => s.SkippedUpdateVersion = update.Version.ToString());
        AvailableUpdate = null;
        StatusText = "Diese Version wird nicht mehr angeboten. Einstellungen → Updates sucht trotzdem danach.";
    }

    [RelayCommand(CanExecute = nameof(HasUpdate))]
    private void DismissUpdate() => AvailableUpdate = null;

    [RelayCommand(CanExecute = nameof(HasUpdate))]
    private void OpenReleasePage()
    {
        if (AvailableUpdate?.ReleasePageUrl is { } url && url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    // ================================================================ Zuletzt geöffnet

    private const int MaxRecentFiles = 8;

    private void AddRecentFile(string path)
    {
        SaveSetting(s =>
        {
            s.RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            s.RecentFiles.Insert(0, path);
            if (s.RecentFiles.Count > MaxRecentFiles) s.RecentFiles.RemoveRange(MaxRecentFiles, s.RecentFiles.Count - MaxRecentFiles);
        });
        RefreshRecentFiles();
    }

    private void RefreshRecentFiles()
    {
        RecentFiles.Clear();
        foreach (string path in _settings.Current.RecentFiles ??= [])
            RecentFiles.Add(DescribeRecent(path));
        OnPropertyChanged(nameof(HasRecentFiles));
    }

    private static RecentEntry DescribeRecent(string path)
    {
        if (path.EndsWith(StepGuidePackage.Extension, StringComparison.OrdinalIgnoreCase))
            return new RecentEntry(path, Path.GetFileNameWithoutExtension(path), Path.GetDirectoryName(path) ?? path);

        // Aufnahmeordner heißen nach Datum – der Titel aus project.json ist aussagekräftiger.
        string label = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        try
        {
            using var stream = File.OpenRead(Path.Combine(path, ProjectStorage.ProjectFileName));
            using var doc = JsonDocument.Parse(stream);
            if (doc.RootElement.TryGetProperty("title", out var title) && title.GetString() is { Length: > 0 } t)
                label = t;
        }
        catch (Exception)
        {
            // Ordner fehlt oder Datei defekt: Ordnernamen anzeigen, Fehler erst beim Öffnen melden.
        }
        return new RecentEntry(path, label, path);
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private void OpenRecent(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        bool exists = path.EndsWith(StepGuidePackage.Extension, StringComparison.OrdinalIgnoreCase)
            ? File.Exists(path)
            : File.Exists(Path.Combine(path, ProjectStorage.ProjectFileName));
        if (!exists)
        {
            _dialogs.ShowError($"Die Anleitung wurde nicht gefunden und wird aus der Liste entfernt:\n{path}");
            SaveSetting(s => s.RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)));
            RefreshRecentFiles();
            return;
        }
        OpenPath(path);
    }

    [RelayCommand]
    private void ClearRecentFiles()
    {
        SaveSetting(s => s.RecentFiles.Clear());
        RefreshRecentFiles();
    }

    // ================================================================ Ordner, Info, Fenster

    [RelayCommand(CanExecute = nameof(CanStart))]
    private void ChangeOutputFolder()
    {
        string? folder = _dialogs.PickFolder("Ordner für neue Aufnahmen wählen", OutputFolder);
        if (folder is null) return;
        SaveSetting(s => s.OutputFolder = folder);
        OutputFolder = _settings.Current.GetEffectiveOutputFolder();
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private void ResetOutputFolder()
    {
        SaveSetting(s => s.OutputFolder = string.Empty);
        OutputFolder = _settings.Current.GetEffectiveOutputFolder();
    }

    [RelayCommand]
    private void OpenLogFolder()
    {
        string folder = Path.GetDirectoryName(Log.FilePath)!;
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }

    public string AppVersion =>
        typeof(MainViewModel).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "?";

    public WindowBounds? MainWindowBounds
    {
        get => _settings.Current.MainWindowBounds;
        set => SaveSetting(s => s.MainWindowBounds = value);
    }

    public void Dispose() => _renderer.Dispose();
}
