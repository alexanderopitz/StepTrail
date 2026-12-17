using System.Diagnostics;
using System.Text.Json;
using StepTrail.Models;

namespace StepTrail.Services;

/// <summary>Lädt/speichert <see cref="AppSettings"/> lokal unter %APPDATA%\StepTrail.</summary>
public sealed class SettingsService
{
    private readonly string _filePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StepTrail", "settings.json");

    public AppSettings Current { get; private set; } = new();

    public void Load()
    {
        try
        {
            if (File.Exists(_filePath))
            {
                using var stream = File.OpenRead(_filePath);
                Current = JsonSerializer.Deserialize<AppSettings>(stream, ProjectStorage.JsonOptions) ?? new AppSettings();
            }
        }
        catch (Exception ex)
        {
            // Defekte Einstellungsdatei: mit Standardwerten weitermachen.
            Debug.WriteLine($"Einstellungen konnten nicht geladen werden: {ex}");
            Current = new AppSettings();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            using var stream = File.Create(_filePath);
            JsonSerializer.Serialize(stream, Current, ProjectStorage.JsonOptions);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Einstellungen konnten nicht gespeichert werden: {ex}");
        }
    }
}
