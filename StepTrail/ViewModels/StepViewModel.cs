using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using StepTrail.Models;
using StepTrail.Services;

namespace StepTrail.ViewModels;

/// <summary>Ein Schritt in der Liste: Nummer, bearbeitbarer Text, Notizen, Miniatur.</summary>
public partial class StepViewModel : ObservableObject
{
    private readonly string _projectFolder;
    private readonly IEditorHost? _host; // null während der Aufnahme (dann nur Anzeige)
    private bool _refreshing;
    private string _text = string.Empty;
    private string _notes = string.Empty;

    [ObservableProperty]
    private int _number;

    [ObservableProperty]
    private string _kindLabel = string.Empty;

    [ObservableProperty]
    private string _sourceLabel = string.Empty;

    [ObservableProperty]
    private bool _hasNotes;

    [ObservableProperty]
    private bool _isCropped;

    [ObservableProperty]
    private ImageSource? _thumbnail;

    public StepViewModel(StepData data, string projectFolder, IEditorHost? host)
    {
        Data = data;
        _projectFolder = projectFolder;
        _host = host;
        Refresh();
        ReloadThumbnailFromDisk();
    }

    public StepData Data { get; private set; }
    public Guid Id => Data.Id;
    public bool IsEditable => _host is not null;

    public string Text
    {
        get => _text;
        set
        {
            if (!SetProperty(ref _text, value) || _refreshing || _host is null) return;
            var data = Data;
            _host.Change(() => data.Text = value, $"text:{Id}");
        }
    }

    public string Notes
    {
        get => _notes;
        set
        {
            if (!SetProperty(ref _notes, value) || _refreshing || _host is null) return;
            var data = Data;
            _host.Change(() => data.Notes = value, $"notes:{Id}");
        }
    }

    /// <summary>Nach Rückgängig/Wiederholen gibt es neue Datenobjekte mit derselben Id.</summary>
    public void Rebind(StepData data)
    {
        Data = data;
        Refresh();
    }

    /// <summary>Übernimmt die Modelldaten in die Anzeige (ohne neue Änderung auszulösen).</summary>
    public void Refresh()
    {
        _refreshing = true;
        try
        {
            Number = Data.Number;
            Text = Data.Text;
            Notes = Data.Notes;
            HasNotes = !string.IsNullOrWhiteSpace(Data.Notes);
            IsCropped = Data.Crop is not null;
            KindLabel = Data.Kind switch
            {
                StepKind.LeftClick => "Klick",
                StepKind.RightClick => "Rechtsklick",
                StepKind.DoubleClick => "Doppelklick",
                StepKind.KeyboardInput => "Eingabe",
                _ => string.Empty,
            };
            string? element = Data.Element is { } e && Data.Kind != StepKind.KeyboardInput
                ? StepTextBuilder.ControlTypeLabel(e.ControlType)
                : null;
            SourceLabel = string.Join(" · ", new[] { element, Data.ProcessName, Data.WindowTitle }.Where(s => !string.IsNullOrWhiteSpace(s)));
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>Gespeichertes Vorschaubild laden (Aufnahme, Projekt öffnen).</summary>
    public void ReloadThumbnailFromDisk()
    {
        if (!string.IsNullOrEmpty(Data.PreviewFile)) _ = LoadThumbnailAsync();
    }

    public void SetThumbnail(ImageSource image) => Thumbnail = image;

    private async Task LoadThumbnailAsync()
    {
        string file = Path.Combine(_projectFolder, Data.PreviewFile.Replace('/', Path.DirectorySeparatorChar));
        var image = await Task.Run(() => TryLoad(file));
        if (image is not null) Thumbnail = image;
    }

    private static BitmapImage? TryLoad(string file)
    {
        // Datei kann gerade ersetzt werden (Doppelklick-Aufwertung) – kurz wiederholen.
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad; // Datei danach nicht gesperrt
                image.DecodePixelWidth = 640;                  // Speicher sparen
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();                                // threadübergreifend nutzbar
                return image;
            }
            catch (IOException)
            {
                Thread.Sleep(50);
            }
            catch (Exception)
            {
                return null;
            }
        }
        return null;
    }
}
