using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StepTrail.Services;

/// <summary>Eine neuere Version, gefunden im neuesten GitHub-Release.</summary>
public sealed record UpdateInfo(
    Version Version,
    string Notes,
    string DownloadUrl,
    string FileName,
    long Size,
    string? Sha256,
    string ReleasePageUrl);

/// <summary>
/// Sucht im neuesten Release eines (öffentlichen) GitHub-Repositorys nach einem neueren Setup
/// (<c>StepTrail-Setup-x.y.z.exe</c>), lädt es herunter, prüft es und startet die stille Installation.
///
/// Es wird nur die öffentliche GitHub-API abgefragt – ohne Zugangsdaten und ohne Daten über den Benutzer.
/// </summary>
public static partial class UpdateService
{
    /// <summary>Kennzeichen für das Setup: wartet, bis StepTrail beendet ist, und startet es danach neu.</summary>
    public const string UpdateSwitch = "/STEPTRAILUPDATE";

    // Erst bei Bedarf erzeugen: CreateClient braucht CurrentVersion (statische Felder starten in Deklarationsreihenfolge).
    private static readonly Lazy<HttpClient> LazyHttp = new(CreateClient);
    private static HttpClient Http => LazyHttp.Value;

    /// <summary>Standard-Repository aus der .csproj (&lt;AssemblyMetadata Include="UpdateRepository" …&gt;).</summary>
    public static string DefaultRepository { get; } =
        typeof(UpdateService).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "UpdateRepository")?.Value ?? string.Empty;

    public static Version CurrentVersion { get; } =
        typeof(UpdateService).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0)) : new Version(0, 0, 0);

    [GeneratedRegex(@"^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})/[A-Za-z0-9._-]{1,100}$")]
    private static partial Regex RepositoryPattern();

    [GeneratedRegex(@"^StepTrail-Setup-[0-9.]+\.exe$", RegexOptions.IgnoreCase)]
    private static partial Regex SetupAssetPattern();

    /// <summary>„besitzer/name“ – auch eine eingefügte GitHub-Adresse wird akzeptiert.</summary>
    public static string? NormalizeRepository(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        string repo = input.Trim();
        foreach (string prefix in new[] { "https://github.com/", "http://github.com/", "github.com/" })
            if (repo.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) repo = repo[prefix.Length..];
        repo = repo.TrimEnd('/');
        if (repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) repo = repo[..^4];
        return RepositoryPattern().IsMatch(repo) ? repo : null;
    }

    /// <summary>Neuere Version oder null, wenn die installierte aktuell ist.</summary>
    public static async Task<UpdateInfo?> CheckAsync(string repository, CancellationToken ct = default)
    {
        string repo = NormalizeRepository(repository)
                      ?? throw new ArgumentException("Bitte das GitHub-Repository als „Besitzer/Name“ angeben.");

        using var response = await Http.GetAsync($"https://api.github.com/repos/{repo}/releases/latest", ct).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            throw new InvalidOperationException(
                $"Im Repository „{repo}“ wurde kein veröffentlichtes Release gefunden (oder das Repository ist privat).");
        if ((int)response.StatusCode == 403)
            throw new InvalidOperationException("GitHub hat die Anfrage vorübergehend begrenzt. Bitte später erneut versuchen.");
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        var root = doc.RootElement;

        string tag = root.GetProperty("tag_name").GetString() ?? string.Empty;
        if (!TryParseVersion(tag, out var latest))
            throw new InvalidOperationException($"Die Versionsnummer des Releases („{tag}“) ist ungültig, erwartet z. B. „v1.2.0“.");
        if (latest <= CurrentVersion) return null;

        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            string name = asset.GetProperty("name").GetString() ?? string.Empty;
            if (!SetupAssetPattern().IsMatch(name)) continue;

            string url = asset.GetProperty("browser_download_url").GetString() ?? string.Empty;
            if (!url.StartsWith($"https://github.com/{repo}/releases/download/", StringComparison.OrdinalIgnoreCase)) continue;

            // GitHub liefert seit 2025 eine SHA-256-Prüfsumme je Datei („sha256:…“).
            string? sha = asset.TryGetProperty("digest", out var d) && d.GetString() is { } digest
                          && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                ? digest[7..]
                : null;

            return new UpdateInfo(
                latest,
                root.TryGetProperty("body", out var body) ? body.GetString() ?? string.Empty : string.Empty,
                url,
                name,
                asset.GetProperty("size").GetInt64(),
                sha,
                root.GetProperty("html_url").GetString() ?? $"https://github.com/{repo}/releases");
        }

        throw new InvalidOperationException(
            $"Das Release {tag} enthält keine Setup-Datei „StepTrail-Setup-{latest}.exe“.");
    }

    /// <summary>Setup in einen eigenen Temp-Ordner laden und prüfen. Liefert den Dateipfad.</summary>
    public static async Task<string> DownloadAsync(UpdateInfo update, IProgress<double>? progress, CancellationToken ct = default)
    {
        string folder = Path.Combine(Path.GetTempPath(), "StepTrail-Update");
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        Directory.CreateDirectory(folder);
        string target = Path.Combine(folder, update.FileName);

        using (var response = await Http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var file = File.Create(target);
            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                done += read;
                if (update.Size > 0) progress?.Report(Math.Min(1.0, (double)done / update.Size));
            }
        }

        long length = new FileInfo(target).Length;
        if (update.Size > 0 && length != update.Size)
            throw new InvalidDataException("Der Download ist unvollständig. Bitte erneut versuchen.");

        if (update.Sha256 is not null)
        {
            string hash;
            await using (var file = File.OpenRead(target))
                hash = Convert.ToHexString(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false));
            if (!hash.Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(target);
                throw new InvalidDataException("Die Prüfsumme des Downloads stimmt nicht. Die Datei wurde verworfen.");
            }
        }

        return target;
    }

    /// <summary>
    /// Setup still starten. Es wartet, bis StepTrail beendet ist (Mutex), installiert über die vorhandene Version
    /// (gleiche Aufgaben wie bei der Erstinstallation) und startet StepTrail danach wieder.
    /// </summary>
    public static void LaunchInstaller(string setupPath)
    {
        Process.Start(new ProcessStartInfo(setupPath)
        {
            UseShellExecute = true,
            Arguments = $"/SILENT /SUPPRESSMSGBOXES /NORESTART /NOCANCEL {UpdateSwitch}",
        });
    }

    private static bool TryParseVersion(string tag, out Version version)
    {
        string text = tag.Trim().TrimStart('v', 'V');
        int dash = text.IndexOfAny(['-', '+']);
        if (dash >= 0) text = text[..dash];
        if (Version.TryParse(text, out var parsed))
        {
            version = new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0));
            return true;
        }
        version = new Version(0, 0, 0);
        return false;
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        // GitHub verlangt einen User-Agent; bewusst ohne Benutzer- oder Rechnerangaben.
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("StepTrail-Updater", CurrentVersion.ToString()));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return client;
    }
}
