using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using StepTrail.Models;

namespace StepTrail.Services;

/// <summary>
/// Das Austauschformat <c>.stepguide</c>: ein ZIP mit <c>project.json</c> und <c>images/*.png</c>
/// (Originalscreenshots + Vorschaubilder). Bearbeitet wird immer eine entpackte Arbeitskopie.
///
/// Beim Öffnen wird jede Datei streng geprüft, denn .stepguide-Dateien können aus fremder Hand stammen:
/// nur bekannte Dateinamen, keine Pfade außerhalb des Zielordners, Größenlimits gegen „ZIP-Bomben“.
/// </summary>
public static partial class StepGuidePackage
{
    public const string Extension = ".stepguide";

    private const long MaxEntrySize = 200L * 1024 * 1024;        // 200 MB je Datei
    private const long MaxTotalSize = 4L * 1024 * 1024 * 1024;   // 4 GB gesamt
    private const int MaxEntries = 20_000;

    /// <summary>Packt Projekt + alle referenzierten Bilder in eine .stepguide-Datei (atomar ersetzt).</summary>
    public static void Pack(GuideProject project, string folder, string targetPath)
    {
        string temp = targetPath + ".tmp";
        try
        {
            using (var zipStream = File.Create(temp))
            using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Create))
            {
                var json = zip.CreateEntry(ProjectStorage.ProjectFileName, CompressionLevel.Optimal);
                using (var entryStream = json.Open())
                    JsonSerializer.Serialize(entryStream, project, ProjectStorage.JsonOptions);

                var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var step in project.Steps)
                {
                    foreach (string relative in new[] { step.ImageFile, step.PreviewFile })
                    {
                        if (string.IsNullOrEmpty(relative) || !written.Add(relative)) continue;
                        string source = PreviewRenderer.FullPath(folder, relative);
                        if (!File.Exists(source)) continue;
                        // PNG ist bereits komprimiert – nochmal komprimieren kostet nur Zeit.
                        zip.CreateEntryFromFile(source, relative, CompressionLevel.NoCompression);
                    }
                }
            }
            File.Move(temp, targetPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    /// <summary>Entpackt eine .stepguide-Datei in einen neuen Ordner und gibt diesen zurück.</summary>
    public static string Extract(string packagePath, string targetFolder)
    {
        Directory.CreateDirectory(Path.Combine(targetFolder, ProjectStorage.ImagesFolderName));
        string root = Path.GetFullPath(targetFolder) + Path.DirectorySeparatorChar;

        using var zip = ZipFile.OpenRead(packagePath);
        if (zip.Entries.Count > MaxEntries)
            throw new InvalidDataException("Die Datei enthält ungewöhnlich viele Einträge.");

        bool hasProject = false;
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            string name = entry.FullName.Replace('\\', '/');
            if (name.EndsWith('/')) continue; // Ordnereintrag

            bool isProject = name == ProjectStorage.ProjectFileName;
            if (!isProject && !AllowedImagePath().IsMatch(name))
                continue; // Unbekanntes wird nicht entpackt

            if (entry.Length > MaxEntrySize || (total += entry.Length) > MaxTotalSize)
                throw new InvalidDataException("Die Datei ist zu groß oder beschädigt.");

            string destination = Path.GetFullPath(Path.Combine(targetFolder, name));
            if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Die Datei enthält ungültige Pfade.");

            // Tatsächliche Größe beim Entpacken begrenzen (die Angabe im ZIP-Verzeichnis kann lügen).
            using (var input = entry.Open())
            using (var output = File.Create(destination))
                CopyLimited(input, output, MaxEntrySize);
            hasProject |= isProject;
        }

        if (!hasProject)
            throw new InvalidDataException("Keine gültige StepTrail-Datei: project.json fehlt.");
        return targetFolder;
    }

    /// <summary>Erlaubte Bildpfade in Projekten – auch für project.json in Ordnern verwendet.</summary>
    public static bool IsAllowedImagePath(string relative) => AllowedImagePath().IsMatch(relative);

    private static void CopyLimited(Stream input, Stream output, long limit)
    {
        var buffer = new byte[81920];
        long copied = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            if ((copied += read) > limit) throw new InvalidDataException("Die Datei ist zu groß oder beschädigt.");
            output.Write(buffer, 0, read);
        }
    }

    [GeneratedRegex(@"^images/[0-9a-fA-F]{32}(_preview)?\.png$")]
    private static partial Regex AllowedImagePath();
}
