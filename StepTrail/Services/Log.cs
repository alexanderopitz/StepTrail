using System.Diagnostics;

namespace StepTrail.Services;

/// <summary>
/// Simple local log at %LOCALAPPDATA%\StepTrail\logs\steptrail.log.
/// Don't call from the hook thread (file I/O)!
/// </summary>
public static class Log
{
    private static readonly object Sync = new();

    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StepTrail", "logs", "steptrail.log");

    public static void Info(string message) => Write("INFO ", message);

    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex is null ? message : $"{message}{Environment.NewLine}{ex}");

    private static void Write(string level, string message)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} [{Environment.CurrentManagedThreadId}] {message}";
        Debug.WriteLine(line);
        try
        {
            lock (Sync)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                // Start over at > 2 MB so the file doesn't grow forever.
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > 2 * 1024 * 1024) info.Delete();
                File.AppendAllText(FilePath, line + Environment.NewLine);
            }
        }
        catch
        {
            // Logging must never disturb the app.
        }
    }
}
