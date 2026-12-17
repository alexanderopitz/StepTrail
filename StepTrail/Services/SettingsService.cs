using System.Diagnostics;
using System.Text.Json;
using StepTrail.Models;

namespace StepTrail.Services;

/// <summary>Loads/saves <see cref="AppSettings"/> locally in %APPDATA%\StepTrail.</summary>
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
            // Broken settings file: continue with defaults.
            Debug.WriteLine($"Settings could not be loaded: {ex}");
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
            Debug.WriteLine($"Settings could not be saved: {ex}");
        }
    }
}
