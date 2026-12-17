using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using StepTrail.Models;

namespace StepTrail.Services;

/// <summary>
/// Stores a recording as a folder with project.json + images\*.png.
/// The same structure is packed into a .stepguide ZIP.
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
        // Store non-ASCII characters and quotes readably (the file is never embedded in HTML).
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

        // Write to a temp file first, then replace: no half-written project.json after a crash.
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
                      ?? throw new InvalidDataException("project.json is empty or invalid.");
        }

        // Image paths come from the file and could be manipulated (e.g. "..\..\anything").
        // Only allow our own scheme images/<guid>.png, ignore everything else.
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
