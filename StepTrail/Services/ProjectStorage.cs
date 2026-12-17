using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using StepTrail.Models;

namespace StepTrail.Services;

/// <summary>
/// Speichert eine Aufnahme als Ordner mit project.json + images\*.png.
/// Dieselbe Struktur wird später (Phase 4) als .stepguide-ZIP verpackt.
/// </summary>
public sealed class ProjectStorage
{
    public const string ProjectFileName = "project.json";
    public const string ImagesFolderName = "images";

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
        // Umlaute und Anführungszeichen lesbar speichern (Datei wird nie in HTML eingebettet).
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string CreateSessionFolder(string rootFolder)
    {
        string baseName = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
        string path = Path.Combine(rootFolder, baseName);
        for (int i = 2; Directory.Exists(path); i++)
            path = Path.Combine(rootFolder, $"{baseName}_{i}");

        Directory.CreateDirectory(Path.Combine(path, ImagesFolderName));
        return path;
    }

    public void Save(GuideProject project, string folder)
    {
        Directory.CreateDirectory(folder);
        string target = Path.Combine(folder, ProjectFileName);
        string temp = target + ".tmp";

        // Erst in Temp-Datei schreiben, dann ersetzen: kein halb geschriebenes project.json bei Absturz.
        using (var stream = File.Create(temp))
            JsonSerializer.Serialize(stream, project, JsonOptions);
        File.Move(temp, target, overwrite: true);
    }

    public GuideProject Load(string folder)
    {
        string file = Path.Combine(folder, ProjectFileName);
        GuideProject project;
        using (var stream = File.OpenRead(file))
        {
            project = JsonSerializer.Deserialize<GuideProject>(stream, JsonOptions)
                      ?? throw new InvalidDataException("project.json ist leer oder ungültig.");
        }

        // Bildpfade stammen aus der Datei und könnten manipuliert sein (z. B. "..\..\irgendwas").
        // Nur das eigene Schema images/<guid>.png zulassen, alles andere ignorieren.
        project.Steps ??= [];
        foreach (var step in project.Steps)
        {
            step.Annotations ??= [];
            step.Text ??= string.Empty;
            step.Notes ??= string.Empty;
            if (!string.IsNullOrEmpty(step.ImageFile) && !StepGuidePackage.IsAllowedImagePath(step.ImageFile)) step.ImageFile = string.Empty;
            if (!string.IsNullOrEmpty(step.PreviewFile) && !StepGuidePackage.IsAllowedImagePath(step.PreviewFile)) step.PreviewFile = string.Empty;
        }
        return project;
    }
}
