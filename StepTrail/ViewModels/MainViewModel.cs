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

/// <summary>An entry of the "Recent" list.</summary>
public sealed record RecentEntry(string Path, string Label, string Detail);

public enum SaveChoice
{
    Save,
    Discard,
    Cancel,
}

/// <summary>
/// View model for the main window (editor) and the recording overlay.
/// Holds the open project; every change goes through <see cref="Change"/> and can therefore be undone.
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
    private string? _packagePath;          // .stepguide file that is also re-packed on save
    private bool _isExtractedPackage;      // working folder is an extracted copy (deleted on close)
    private string? _savedSnapshot;
    private int _changeDepth;
    private string? _changeSnapshot;
    private string? _changeMergeKey;
    private IReadOnlyList<StepViewModel> _selectedSteps = [];
    private string? _appendBaseline;       // state before "Continue recording" (for undo), null = normal recording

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

    /// <summary>An export is running – editing and recording are locked until it finishes.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable))]
    private bool _isBusy;

    // ---- Recording settings (settings window) ----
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

    /// <summary>Hint in the settings window when a shortcut could not be applied.</summary>
    [ObservableProperty]
    private string _hotkeyError = string.Empty;

    [ObservableProperty]
    private string _outputFolder = string.Empty;

    /// <summary>Light, dark or like Windows – applied immediately.</summary>
    [ObservableProperty]
    private AppTheme _theme;

    public IReadOnlyList<Option<AppTheme>> ThemeOptions { get; } =
    [
        new(AppTheme.System, "Use Windows setting"),
        new(AppTheme.Light, "Light"),
        new(AppTheme.Dark, "Dark"),
    ];

    partial void OnThemeChanged(AppTheme value)
    {
        SaveSetting(s => s.Theme = value);
        ThemeService.Apply(value);
    }

    public MainViewModel(RecordingService recording, SettingsService settings, ProjectStorage storage, IDialogService dialogs)
    {
        _recording = recording;
        _settings = settings;
        _storage = storage;
        _dialogs = dialogs;
        _ui = SynchronizationContext.Current
              ?? throw new InvalidOperationException("MainViewModel must be created on the UI thread.");

        var s = settings.Current;
        _theme = s.Theme;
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
        _statusText = $"Ready. Start a recording with the button or {StartStopHotkeyText}.";

        Editor = new ImageEditorViewModel(this);
        RefreshRecentFiles();

        // Events arrive on background threads -> marshal them to the UI thread.
        _recording.StepAdded += (_, step) => _ui.Post(_ => OnStepAdded(step), null);
        _recording.StepUpdated += (_, step) => _ui.Post(_ => OnStepUpdated(step), null);
        _recording.StateChanged += (_, state) => _ui.Post(_ => State = state, null);
        _recording.Error += (_, ex) => _ui.Post(_ => StatusText = $"Recording error: {ex.Message}", null);
        _renderer.ThumbnailReady += (id, image) => _ui.Post(_ => OnThumbnailReady(id, image), null);
    }

    public ImageEditorViewModel Editor { get; }
    public ObservableCollection<StepViewModel> Steps { get; } = [];
    public ObservableCollection<RecentEntry> RecentFiles { get; } = [];
    public bool HasRecentFiles => RecentFiles.Count > 0;

    /// <summary>Welcome view (start recording, recent guides) while no guide is open.</summary>
    public bool ShowWelcome => !HasProject && IsIdle;

    public bool IsIdle => State == RecordingState.Idle;
    public bool IsActive => State != RecordingState.Idle;
    public bool IsPaused => State == RecordingState.Paused;
    public bool HasProject => _project is not null;
    public bool IsEditable => IsIdle && HasProject && !IsBusy;
    public int StepCount => Steps.Count;
    public string PauseButtonText => IsPaused ? "▶ Resume" : "❚❚ Pause";
    public string OverlayStatusText => IsPaused ? "Paused" : "Recording";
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
        new(CaptureMode.Monitor, "Entire monitor"),
        new(CaptureMode.ActiveWindow, "Clicked window only"),
    ];

    public IReadOnlyList<Option<MarkerShape>> MarkerShapeOptions { get; } =
    [
        new(MarkerShape.Circle, "Circle"),
        new(MarkerShape.Rectangle, "Rectangle"),
    ];

    /// <summary>The window reacts to these (minimize, show/hide the overlay).</summary>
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

    /// <summary>Bring the display in line with the (changed or replaced) model.</summary>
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

    /// <summary>Match the Steps collection's order and content to the model, reusing existing view models.</summary>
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

    /// <summary>Multi-selection of the list (set by the window).</summary>
    public void SetSelectedSteps(IEnumerable<StepViewModel> steps)
    {
        _selectedSteps = steps.OrderBy(s => Steps.IndexOf(s)).ToList();
        RefreshCommands();
    }

    // ================================================================ Load / save project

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
    /// Before closing/switching: ask and save if needed. false = cancel the operation.
    /// Afterwards, images of deleted steps are cleaned up.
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
    /// Remove images of deleted/merged steps only on close (until then "Undo" still needs them).
    /// The saved project.json is authoritative.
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

            // Only touch our own files (GUID names), never foreign files in the folder.
            var ownFile = new Regex("^[0-9a-f]{32}(_preview)?\\.png(\\.tmp)?$", RegexOptions.IgnoreCase);
            foreach (string file in Directory.EnumerateFiles(images))
            {
                string name = Path.GetFileName(file);
                if (ownFile.IsMatch(name) && !referenced.Contains(name)) File.Delete(file);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Cleaning up unused images failed", ex);
        }
    }

    /// <summary>Remove the extracted working copy of a .stepguide file – only inside our own folder.</summary>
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
            Log.Error("Working copy could not be deleted", ex);
        }
    }

    /// <summary>Opened .stepguide files are extracted here for editing.</summary>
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
            StatusText = $"Saved: {_packagePath ?? Path.Combine(ProjectFolder, ProjectStorage.ProjectFileName)}";
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Saving failed", ex);
            _dialogs.ShowError($"Saving failed: {ex.Message}");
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

    /// <summary>Opens a .stepguide file, a project.json or a recording folder (also from the command line).</summary>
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
                StatusText = $"Loaded {StepCount} steps from {path}";
            }
            else
            {
                string folder = Directory.Exists(path) ? path : Path.GetDirectoryName(path)!;
                LoadProject(_storage.Load(folder), folder);
                AddRecentFile(Path.GetFullPath(folder));
                StatusText = $"Loaded {StepCount} steps from {folder}";
            }
        }
        catch (Exception ex)
        {
            if (extracted is not null) DeleteExtractedFolder(extracted);
            Log.Error($"Opening failed: {path}", ex);
            _dialogs.ShowError($"The guide could not be opened: {ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void SavePackageAs()
    {
        if (_project is null) return;
        string? target = _dialogs.PickSaveFile(
            "Save as StepTrail file",
            "StepTrail guide (*.stepguide)|*.stepguide",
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

        bool images = ExportService.IsImageFormat(format);
        string? target;
        if (images)
        {
            // The images go into a subfolder named after the guide inside the chosen folder.
            string? parent = _dialogs.PickFolder(
                $"Export as {ExportService.DisplayName(format)} – choose a folder (a subfolder named after the guide is created)",
                ExportFolder());
            if (parent is null) return;
            target = Path.Combine(parent, ExportPreparer.SafeFileName(GuideTitle));
        }
        else
        {
            string extension = ExportService.FileExtension(format);
            target = _dialogs.PickSaveFile(
                $"Export as {ExportService.DisplayName(format)}",
                ExportService.DialogFilter(format),
                ExportPreparer.SafeFileName(GuideTitle) + extension,
                ExportFolder());
            if (target is null) return;
            if (!target.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) target += extension;
        }

        // Export a copy – nothing in the background may hold on to the open project.
        var copy = JsonSerializer.Deserialize<GuideProject>(Snapshot(), SnapshotJson)!;
        IsBusy = true;
        try
        {
            var progress = new Progress<string>(message => StatusText = message);
            await ExportService.ExportAsync(format, copy, ProjectFolder, target, progress);
            RememberExportFolder(target);
            StatusText = $"Exported: {target}";
            Log.Info($"Export {format}: {target}");
        }
        catch (Exception ex)
        {
            Log.Error($"Export {format} failed", ex);
            StatusText = "Export failed.";
            _dialogs.ShowError($"The export failed: {ex.Message}");
            return;
        }
        finally
        {
            IsBusy = false;
        }

        if (images)
        {
            if (_dialogs.Confirm($"Export finished:\n{target}\n\nOpen the folder now?"))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{target}\"") { UseShellExecute = true });
            return;
        }

        if (_dialogs.Confirm($"Export finished:\n{target}\n\nOpen the file now?"))
        {
            try
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
            catch (Exception)
            {
                // No program for this file type (common for .md): show the folder with the file selected.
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

    // ================================================================ Undo / redo

    private bool CanUndo() => IsEditable && _history.CanUndo;
    private bool CanRedo() => IsEditable && _history.CanRedo;

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        if (RestoreSnapshot(_history.Undo(Snapshot()))) StatusText = "Undone.";
    }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        if (RestoreSnapshot(_history.Redo(Snapshot()))) StatusText = "Redone.";
    }

    private bool RestoreSnapshot(string? snapshot)
    {
        if (snapshot is null) return false;
        int selectedIndex = SelectedStep is null ? -1 : Steps.IndexOf(SelectedStep);
        _project = JsonSerializer.Deserialize<GuideProject>(snapshot, SnapshotJson);
        AfterModelChanged(snapshot);

        // If the selected step disappeared (e.g. appended steps were undone): select a neighbor.
        if (SelectedStep is null && selectedIndex >= 0 && Steps.Count > 0)
            SelectedStep = Steps[Math.Min(selectedIndex, Steps.Count - 1)];
        return true;
    }

    // ================================================================ Step list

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

    /// <summary>For drag and drop and the arrow buttons.</summary>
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
        StatusText = $"Step moved to position {newIndex + 1}.";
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
        StatusText = ids.Count == 1 ? "Step deleted (Ctrl+Z undoes it)." : $"{ids.Count} steps deleted (Ctrl+Z undoes it).";
    }

    private bool CanMerge() => IsEditable && _selectedSteps.Count >= 2;

    /// <summary>
    /// Merges the selected steps into the first one: texts and notes are concatenated,
    /// the first step's image and marker are kept.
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
        StatusText = $"{ids.Count} steps merged.";
    }

    /// <summary>Regenerate the step text from the recorded data (discards custom wording).</summary>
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

    // ================================================================ Recording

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
            StatusText = "Recording … every click becomes a step.";
            RecordingStarted?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            StatusText = $"Recording could not be started: {ex.Message}";
            _dialogs.ShowError(StatusText);
        }
    }

    [RelayCommand(CanExecute = nameof(CanPauseOrStop))]
    private void TogglePause()
    {
        if (State == RecordingState.Recording)
        {
            _recording.Pause();
            StatusText = "Recording paused.";
        }
        else if (State == RecordingState.Paused)
        {
            _recording.Resume();
            StatusText = "Recording …";
        }
    }

    [RelayCommand(CanExecute = nameof(CanPauseOrStop))]
    private async Task StopAsync()
    {
        try
        {
            StatusText = "Finishing the recording …";
            var result = await _recording.StopAsync();
            if (result is not null)
            {
                State = RecordingState.Idle; // otherwise the event only arrives later via the UI thread
                if (_appendBaseline is not null)
                {
                    FinishAppend(result.Project, _appendBaseline);
                }
                else
                {
                    LoadProject(result.Project, result.Folder);
                    AddRecentFile(result.Folder);
                    StatusText = $"{result.Project.Steps.Count} steps saved in {result.Folder}";
                }
            }
        }
        catch (Exception ex)
        {
            StatusText = $"Error while saving: {ex.Message}";
            _dialogs.ShowError(StatusText);
        }
        finally
        {
            _appendBaseline = null;
            RecordingStopped?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// "Continue recording": append new steps to the open guide.
    /// Unsaved changes are saved first because the recording writes project.json continuously.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private void ContinueRecording()
    {
        if (_project is null || ProjectFolder is null) return;
        if (IsDirty && !SaveCore()) return;

        string baseline = Snapshot();
        try
        {
            // The recording service works in the background – it gets its own copy.
            var copy = JsonSerializer.Deserialize<GuideProject>(baseline, SnapshotJson)!;
            _appendBaseline = baseline;
            _recording.Start(copy, ProjectFolder);
            StatusText = $"Recording … new steps are appended from number {StepCount + 1}.";
            RecordingStarted?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _appendBaseline = null;
            StatusText = $"Recording could not be started: {ex.Message}";
            _dialogs.ShowError(StatusText);
        }
    }

    /// <summary>Apply the result of "Continue recording" – as one undoable change.</summary>
    private void FinishAppend(GuideProject project, string baseline)
    {
        int before = _project?.Steps.Count ?? 0;
        _project = project;
        Renumber(project);

        // Entries added during recording are display-only view models – replace them with editable ones.
        for (int i = Steps.Count - 1; i >= 0; i--)
            if (!Steps[i].IsEditable) Steps.RemoveAt(i);

        int added = project.Steps.Count - before;
        if (added > 0) _history.Record(baseline, null);
        // Recording folder: project.json is already written. A .stepguide file still has to be re-packed.
        if (_packagePath is null) _savedSnapshot = Snapshot();
        AfterModelChanged();

        if (added > 0) SelectedStep = Steps[before];
        StatusText = added switch
        {
            0 => "No new steps recorded.",
            1 => "1 step appended (Ctrl+Z undoes it).",
            _ => $"{added} steps appended (Ctrl+Z undoes it).",
        } + (_packagePath is not null && added > 0 ? " Save to write them into the .stepguide file." : "");
    }

    /// <summary>For the global start/stop hotkey.</summary>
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

    // ================================================================ Save settings immediately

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

    // ================================================================ Keyboard shortcuts

    public string StartStopHotkeyText => HotkeyStartStop.DisplayText;
    public string PauseHotkeyText => HotkeyPause.DisplayText;

    partial void OnHotkeyStartStopChanged(HotkeyGesture value) => ApplyHotkeys();
    partial void OnHotkeyPauseChanged(HotkeyGesture value) => ApplyHotkeys();

    private void ApplyHotkeys()
    {
        if (HotkeyStartStop == HotkeyPause)
        {
            HotkeyError = $"{HotkeyStartStop.DisplayText} is used twice – choose two different shortcuts.";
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

    /// <summary>The window then closes without asking again (the update is being installed).</summary>
    public event EventHandler? ShutdownRequested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate), nameof(UpdateBannerText))]
    [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand), nameof(SkipUpdateCommand), nameof(DismissUpdateCommand), nameof(OpenReleasePageCommand))]
    private UpdateInfo? _availableUpdate;

    /// <summary>Result of the last check or the download progress (Settings → Updates).</summary>
    [ObservableProperty]
    private string _updateStatus = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand), nameof(InstallUpdateCommand))]
    private bool _isUpdating;

    public bool HasUpdate => AvailableUpdate is not null;

    public string UpdateBannerText => AvailableUpdate is { } u
        ? $"StepTrail {u.Version} is available (installed: {AppVersion})."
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

    /// <summary>
    /// Fixed update source, built into the app (StepTrail.csproj, &lt;AssemblyMetadata Include="UpdateRepository"&gt;).
    /// Users can't change it; a fork changes it there.
    /// </summary>
    private static string? EffectiveUpdateRepository => UpdateService.NormalizeRepository(UpdateService.DefaultRepository);

    /// <summary>Shown read-only in the settings.</summary>
    public string UpdateSourceText => EffectiveUpdateRepository is { } repo ? $"github.com/{repo}" : "(none built in)";

    /// <summary>At startup, silently: errors (offline, no release …) only go to the log.</summary>
    public async Task CheckForUpdatesOnStartupAsync()
    {
        if (!_settings.Current.CheckForUpdates || EffectiveUpdateRepository is not { } repo) return;
        try
        {
            var update = await UpdateService.CheckAsync(repo);
            if (update is not null && update.Version.ToString() != _settings.Current.SkippedUpdateVersion)
            {
                AvailableUpdate = update;
                Log.Info($"Update available: {update.Version} ({update.DownloadUrl})");
            }
        }
        catch (Exception ex)
        {
            Log.Error("Update check at startup failed", ex);
        }
    }

    private bool CanCheckForUpdates() => !IsUpdating;

    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    private async Task CheckForUpdatesAsync()
    {
        if (EffectiveUpdateRepository is not { } repo)
        {
            UpdateStatus = "Enter the GitHub repository first.";
            return;
        }

        IsUpdating = true;
        UpdateStatus = "Checking for updates …";
        try
        {
            var update = await UpdateService.CheckAsync(repo);
            AvailableUpdate = update; // also offer a skipped version again – the user asked explicitly
            UpdateStatus = update is null
                ? $"StepTrail {AppVersion} is up to date."
                : $"Version {update.Version} is available.";
        }
        catch (Exception ex)
        {
            Log.Error("Update check failed", ex);
            UpdateStatus = ex is HttpRequestException or TaskCanceledException
                ? "GitHub can't be reached. Check your internet connection."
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
            _dialogs.ShowError("Stop the running recording first.");
            return;
        }
        if (!_dialogs.Confirm($"Download and install StepTrail {update.Version} now?\n\n" +
                              "StepTrail closes briefly and restarts automatically afterwards."))
            return;

        // Close the open guide (asks to save if needed) – after that nothing can be lost.
        if (!CloseProject()) return;

        IsUpdating = true;
        IsBusy = true;
        try
        {
            var progress = new Progress<double>(p =>
                StatusText = UpdateStatus = $"Downloading update … {p:P0}");
            string setup = await UpdateService.DownloadAsync(update, progress);
            Log.Info($"Update {update.Version} downloaded, starting setup: {setup}");
            StatusText = UpdateStatus = "Installing update – StepTrail restarts in a moment …";
            UpdateService.LaunchInstaller(setup);
            ShutdownRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            Log.Error("Update failed", ex);
            StatusText = UpdateStatus = "Update failed.";
            _dialogs.ShowError(ex is System.ComponentModel.Win32Exception { NativeErrorCode: 1223 }
                ? "The installation was canceled."
                : $"The update failed: {ex.Message}");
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
        StatusText = "This version won't be offered again. Settings → Updates still finds it.";
    }

    [RelayCommand(CanExecute = nameof(HasUpdate))]
    private void DismissUpdate() => AvailableUpdate = null;

    [RelayCommand(CanExecute = nameof(HasUpdate))]
    private void OpenReleasePage()
    {
        if (AvailableUpdate?.ReleasePageUrl is { } url && url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    // ================================================================ Recent guides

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

        // Recording folders are named by date – the title from project.json says more.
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
            // Folder missing or file broken: show the folder name, report the error only when opening.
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
            _dialogs.ShowError($"The guide wasn't found and will be removed from the list:\n{path}");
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

    // ================================================================ Folders, info, window

    [RelayCommand(CanExecute = nameof(CanStart))]
    private void ChangeOutputFolder()
    {
        string? folder = _dialogs.PickFolder("Choose a folder for new recordings", OutputFolder);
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
