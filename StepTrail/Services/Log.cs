using System.Diagnostics;

namespace StepTrail.Services;

/// <summary>
/// Einfaches lokales Protokoll unter %LOCALAPPDATA%\StepTrail\logs\steptrail.log.
/// Nicht vom Hook-Thread aus aufrufen (Datei-I/O)!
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
                // Bei > 2 MB neu beginnen, damit die Datei nicht endlos wächst.
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > 2 * 1024 * 1024) info.Delete();
                File.AppendAllText(FilePath, line + Environment.NewLine);
            }
        }
        catch
        {
            // Protokollieren darf nie die App stören.
        }
    }
}
