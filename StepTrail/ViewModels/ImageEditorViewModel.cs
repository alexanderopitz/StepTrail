using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StepTrail.Models;
using StepTrail.Services;

namespace StepTrail.ViewModels;

public enum EditorTool
{
    Select,
    Arrow,
    Rectangle,
    Text,
    Pixelate,
    Blackout,
    Crop,
}

/// <summary>
/// State of the image editor for the selected step: tool, selection and its properties.
/// The drawing surface (<c>ImageEditorSurface</c>) reads <see cref="Step"/>/<see cref="Image"/> and changes
/// the model via <see cref="BeginEdit"/>/<see cref="EndEdit"/> so everything can be undone.
/// </summary>
public partial class ImageEditorViewModel : ObservableObject
{
    public static IReadOnlyList<string> Palette { get; } =
        ["#E53935", "#FB8C00", "#FDD835", "#43A047", "#1E88E5", "#8E24AA", "#000000", "#FFFFFF"];

    private readonly IEditorHost _host;
    private readonly Dictionary<string, BitmapSource> _imageCache = new();
    private readonly Queue<string> _imageCacheOrder = new();
    private string? _imagePath;
    private int _loadVersion;
    private bool _syncing;
    private Guid? _selectedId;
    private bool _markerSelected;

    // Defaults for new annotations
    private string _defaultColor = "#E53935";
    private double _defaultThickness = 4;
    private double _defaultFontSize = 28;

    [ObservableProperty]
    private EditorTool _tool = EditorTool.Select;

    [ObservableProperty]
    private bool _hasImage;

    [ObservableProperty]
    private string _placeholderText = "Select a step on the left.";

    [ObservableProperty]
    private string _color = "#E53935";

    [ObservableProperty]
    private double _thickness = 4;

    [ObservableProperty]
    private double _fontSize = 28;

    [ObservableProperty]
    private string _annotationText = string.Empty;

    [ObservableProperty]
    private MarkerShape _markerShape;

    public ImageEditorViewModel(IEditorHost host)
    {
        _host = host;
    }

    public StepData? Step { get; private set; }

    /// <summary>Original screenshot as BGRA32 (for display and pixelation).</summary>
    public BitmapSource? Image { get; private set; }

    public Annotation? SelectedAnnotation =>
        _selectedId is { } id ? Step?.Annotations.FirstOrDefault(a => a.Id == id) : null;

    public bool IsMarkerSelected => _markerSelected && Step?.Marker is not null;

    public bool HasSelection => SelectedAnnotation is not null || IsMarkerSelected;
    public bool IsTextSelected => SelectedAnnotation?.Kind == AnnotationKind.Text;
    public bool ShowColor => SelectedAnnotation?.Kind != AnnotationKind.Pixelate;
    public bool ShowThickness => IsMarkerSelected || SelectedAnnotation?.Kind is AnnotationKind.Arrow or AnnotationKind.Rectangle
                                 || (!HasSelection && Tool is EditorTool.Arrow or EditorTool.Rectangle);
    public bool ShowFontSize => IsTextSelected || (!HasSelection && Tool == EditorTool.Text);

    public string SelectionLabel => IsMarkerSelected
        ? "Click marker"
        : SelectedAnnotation?.Kind switch
        {
            AnnotationKind.Arrow => "Arrow",
            AnnotationKind.Rectangle => "Rectangle",
            AnnotationKind.Text => "Text",
            AnnotationKind.Pixelate => "Pixelation",
            AnnotationKind.Blackout => "Black-out",
            _ => "Nothing selected – defaults for new elements",
        };

    public IReadOnlyList<Option<MarkerShape>> MarkerShapeOptions { get; } =
    [
        new(MarkerShape.Circle, "Circle"),
        new(MarkerShape.Rectangle, "Rectangle"),
    ];

    /// <summary>Redraw the drawing surface.</summary>
    public event EventHandler? Invalidated;

    /// <summary>A new text was created – focus the input field.</summary>
    public event EventHandler? TextEditRequested;

    // ------------------------------------------------------------ Load / refresh

    /// <summary>Another step was selected.</summary>
    public void Show(StepData? step)
    {
        if (Step?.Id != step?.Id) ClearSelectionCore();
        Step = step;
        LoadImage();
        SyncFromSelection();
    }

    /// <summary>The model changed (also through undo): resolve the objects again.</summary>
    public void Refresh()
    {
        if (Step is not null) Step = _host.FindStep(Step.Id);
        if (Step is null) ClearSelectionCore();
        LoadImage();
        SyncFromSelection();
    }

    public void Invalidate() => Invalidated?.Invoke(this, EventArgs.Empty);

    private async void LoadImage()
    {
        string? folder = _host.ProjectFolder;
        string? path = Step is { ImageFile.Length: > 0 } s && folder is not null
            ? PreviewRenderer.FullPath(folder, s.ImageFile)
            : null;

        if (path == _imagePath && (Image is not null || path is null))
        {
            Invalidate();
            return;
        }

        int version = ++_loadVersion;
        _imagePath = path;
        Image = null;
        HasImage = false;
        PlaceholderText = Step is null ? "Select a step on the left." : path is null ? "This step has no image." : "Loading image …";
        Invalidate();
        if (path is null) return;

        BitmapSource? image;
        if (!_imageCache.TryGetValue(path, out image))
        {
            image = await Task.Run(() => TryLoad(path));
            if (image is not null)
            {
                _imageCache[path] = image;
                _imageCacheOrder.Enqueue(path);
                while (_imageCacheOrder.Count > 4) _imageCache.Remove(_imageCacheOrder.Dequeue());
            }
        }

        if (version != _loadVersion) return; // another step was selected meanwhile
        Image = image;
        HasImage = image is not null;
        PlaceholderText = image is null ? "The image could not be loaded." : string.Empty;
        Invalidate();
    }

    private static BitmapSource? TryLoad(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var decoded = new BitmapImage();
            decoded.BeginInit();
            decoded.CacheOption = BitmapCacheOption.OnLoad;
            decoded.StreamSource = stream;
            decoded.EndInit();
            var bgra = new FormatConvertedBitmap(decoded, PixelFormats.Bgra32, null, 0);
            var result = new WriteableBitmap(bgra); // fully decoded, no deferred conversion while drawing
            result.Freeze();
            return result;
        }
        catch (Exception ex)
        {
            Log.Error($"Image could not be loaded: {path}", ex);
            return null;
        }
    }

    // ------------------------------------------------------------ Selection

    public void Select(Annotation? annotation)
    {
        _selectedId = annotation?.Id;
        _markerSelected = false;
        SyncFromSelection();
    }

    public void SelectMarker()
    {
        _selectedId = null;
        _markerSelected = Step?.Marker is not null;
        SyncFromSelection();
    }

    public void ClearSelection()
    {
        ClearSelectionCore();
        SyncFromSelection();
    }

    private void ClearSelectionCore()
    {
        _selectedId = null;
        _markerSelected = false;
    }

    /// <summary>Fill the property fields from the selection (or the defaults).</summary>
    private void SyncFromSelection()
    {
        if (_selectedId is not null && SelectedAnnotation is null) _selectedId = null;

        _syncing = true;
        try
        {
            if (SelectedAnnotation is { } a)
            {
                Color = a.Color;
                Thickness = a.Thickness;
                FontSize = a.FontSize;
                AnnotationText = a.Text ?? string.Empty;
            }
            else if (IsMarkerSelected)
            {
                var m = Step!.Marker!;
                Color = m.Color;
                Thickness = m.Thickness;
                MarkerShape = m.Shape;
            }
            else
            {
                Color = _defaultColor;
                Thickness = _defaultThickness;
                FontSize = _defaultFontSize;
                AnnotationText = string.Empty;
            }
        }
        finally
        {
            _syncing = false;
        }

        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(IsMarkerSelected));
        OnPropertyChanged(nameof(IsTextSelected));
        OnPropertyChanged(nameof(ShowColor));
        OnPropertyChanged(nameof(ShowThickness));
        OnPropertyChanged(nameof(ShowFontSize));
        OnPropertyChanged(nameof(SelectionLabel));
        DeleteSelectionCommand.NotifyCanExecuteChanged();
        Invalidate();
    }

    // ------------------------------------------------------------ Properties → model

    partial void OnColorChanged(string value)
    {
        if (_syncing || !MarkerRenderer.IsValidColor(value)) return;
        string color = "#" + value.Trim().TrimStart('#').ToUpperInvariant();

        if (SelectedAnnotation is { } a)
            _host.Change(() => a.Color = color, $"color:{a.Id}");
        else if (IsMarkerSelected && Step!.Marker is { } m)
            _host.Change(() => m.Color = color, $"color:marker:{Step.Id}");
        else
            _defaultColor = color;
    }

    partial void OnThicknessChanged(double value)
    {
        if (_syncing) return;
        value = Math.Clamp(Math.Round(value), 1, 30);

        if (SelectedAnnotation is { } a)
            _host.Change(() => a.Thickness = value, $"thickness:{a.Id}");
        else if (IsMarkerSelected && Step!.Marker is { } m)
            _host.Change(() => m.Thickness = value, $"thickness:marker:{Step.Id}");
        else
            _defaultThickness = value;
    }

    partial void OnFontSizeChanged(double value)
    {
        if (_syncing) return;
        value = Math.Clamp(Math.Round(value), 8, 160);

        if (SelectedAnnotation is { Kind: AnnotationKind.Text } a)
            _host.Change(() => a.FontSize = value, $"fontsize:{a.Id}");
        else
            _defaultFontSize = value;
    }

    partial void OnAnnotationTextChanged(string value)
    {
        if (_syncing) return;
        if (SelectedAnnotation is { Kind: AnnotationKind.Text } a)
            _host.Change(() => a.Text = value, $"annotationtext:{a.Id}");
    }

    partial void OnMarkerShapeChanged(MarkerShape value)
    {
        if (_syncing || !IsMarkerSelected || Step!.Marker is not { } m) return;
        _host.Change(() => m.Shape = value);
    }

    partial void OnToolChanged(EditorTool value)
    {
        if (value != EditorTool.Select) ClearSelection();
        OnPropertyChanged(nameof(ShowThickness));
        OnPropertyChanged(nameof(ShowFontSize));
        Invalidate();
    }

    // ------------------------------------------------------------ Commands

    [RelayCommand]
    private void SetColor(string color) => Color = color;

    [RelayCommand]
    private void SelectTool(EditorTool tool) => Tool = tool;

    private bool CanDeleteSelection() => HasSelection;

    [RelayCommand(CanExecute = nameof(CanDeleteSelection))]
    private void DeleteSelection()
    {
        var step = Step;
        if (step is null) return;

        if (SelectedAnnotation is { } a)
            _host.Change(() => step.Annotations.Remove(a));
        else if (IsMarkerSelected)
            _host.Change(() => step.Marker = null);
        ClearSelection();
    }

    [RelayCommand]
    private void CropAroundClick()
    {
        if (Step is not { } step) return;
        var crop = CropHelper.AroundClick(step, _host.Settings.AutoCropWidth, _host.Settings.AutoCropHeight);
        if (crop is not null) _host.Change(() => step.Crop = crop);
    }

    public void SetCrop(PixelRect? crop)
    {
        if (Step is { } step && crop is not null) _host.Change(() => step.Crop = crop);
    }

    [RelayCommand]
    private void ClearCrop()
    {
        if (Step is { Crop: not null } step) _host.Change(() => step.Crop = null);
    }

    /// <summary>Move the selection with the arrow keys.</summary>
    public void Nudge(double dx, double dy)
    {
        if (SelectedAnnotation is { } a)
            _host.Change(() => { a.X += dx; a.Y += dy; }, $"nudge:{a.Id}");
        else if (IsMarkerSelected && Step!.Marker is { } m)
            _host.Change(() => { m.X += dx; m.Y += dy; }, $"nudge:marker:{Step.Id}");
    }

    // ------------------------------------------------------------ Interface for the drawing surface

    public void BeginEdit() => _host.BeginChange();

    public void EndEdit() => _host.EndChange();

    /// <summary>New annotation with the current defaults (call within BeginEdit/EndEdit).</summary>
    public Annotation AddAnnotation(AnnotationKind kind, double x, double y)
    {
        var a = new Annotation
        {
            Kind = kind,
            X = x,
            Y = y,
            Color = kind == AnnotationKind.Blackout ? "#000000" : _defaultColor,
            Thickness = _defaultThickness,
            FontSize = _defaultFontSize,
            Text = kind == AnnotationKind.Text ? "Text" : null,
        };
        Step!.Annotations.Add(a);
        _selectedId = a.Id;
        _markerSelected = false;
        return a;
    }

    public void RemoveAnnotation(Annotation a)
    {
        Step?.Annotations.Remove(a);
        if (_selectedId == a.Id) _selectedId = null;
    }

    /// <summary>After creating an element, return to the select tool and show its properties.</summary>
    public void FinishCreate(Annotation created)
    {
        Tool = EditorTool.Select;
        Select(created);
        if (created.Kind == AnnotationKind.Text) TextEditRequested?.Invoke(this, EventArgs.Empty);
    }
}
