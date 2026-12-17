using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using StepTrail.Models;
using PixelFormat = System.Drawing.Imaging.PixelFormat;

namespace StepTrail.Services;

/// <summary>
/// Keeps previews up to date:
/// – Thumbnails for the step list are recomputed in the background after every image change (in memory only).
/// – The preview PNGs on disk are only written on save so they always match project.json.
/// All public methods except the event run on the UI thread.
/// </summary>
public sealed class PreviewRenderer : IDisposable
{
    private const int ThumbnailWidth = 640;

    private static readonly JsonSerializerOptions CompactJson = new(ProjectStorage.JsonOptions) { WriteIndented = false };

    private readonly Dictionary<Guid, string> _thumbnailKeys = new();
    private readonly Dictionary<Guid, string> _diskKeys = new();
    private readonly ConcurrentDictionary<Guid, string> _latestRequest = new();
    private readonly Channel<(StepData Step, string Folder, string Key)> _queue =
        Channel.CreateUnbounded<(StepData, string, string)>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    private readonly Task _worker;

    // Used only by the worker thread: recently loaded originals (dragging a shape renders the same image often).
    private readonly Dictionary<string, Bitmap> _sourceCache = new();
    private readonly Queue<string> _sourceOrder = new();

    public PreviewRenderer()
    {
        _worker = Task.Run(WorkerAsync);
    }

    /// <summary>Thumbnail ready (worker thread; the image is frozen).</summary>
    public event Action<Guid, BitmapSource>? ThumbnailReady;

    /// <summary>New project: the state on disk counts as current.</summary>
    public void Reset(GuideProject? project)
    {
        _thumbnailKeys.Clear();
        _diskKeys.Clear();
        _latestRequest.Clear();
        if (project is null) return;
        foreach (var step in project.Steps)
        {
            string key = RenderKey(step);
            _thumbnailKeys[step.Id] = key;
            _diskKeys[step.Id] = key;
        }
    }

    /// <summary>Recomputes thumbnails for all steps whose image data changed.</summary>
    public void RequestThumbnails(GuideProject project, string folder)
    {
        foreach (var step in project.Steps)
        {
            if (string.IsNullOrEmpty(step.ImageFile)) continue;
            string key = RenderKey(step);
            if (_thumbnailKeys.TryGetValue(step.Id, out var known) && known == key) continue;

            _thumbnailKeys[step.Id] = key;
            _latestRequest[step.Id] = key;
            _queue.Writer.TryWrite((Clone(step), folder, key));
        }
    }

    /// <summary>Writes the preview PNGs of all changed steps (synchronously, on save).</summary>
    public void WritePreviews(GuideProject project, string folder)
    {
        foreach (var step in project.Steps)
        {
            if (string.IsNullOrEmpty(step.ImageFile) || string.IsNullOrEmpty(step.PreviewFile)) continue;
            string key = RenderKey(step);
            if (_diskKeys.TryGetValue(step.Id, out var known) && known == key) continue;

            using (var source = LoadBitmap(FullPath(folder, step.ImageFile)))
            using (var rendered = StepImageRenderer.Render(source, step))
            {
                string target = FullPath(folder, step.PreviewFile);
                string temp = target + ".tmp";
                rendered.Save(temp, ImageFormat.Png);
                File.Move(temp, target, overwrite: true);
            }
            _diskKeys[step.Id] = key;
        }
    }

    /// <summary>Everything that affects the finished image – if none of it changes, nothing needs recomputing.</summary>
    public static string RenderKey(StepData s) =>
        JsonSerializer.Serialize(new { s.ImageFile, s.Kind, s.ClickPoint, s.Marker, s.Crop, s.Annotations }, CompactJson);

    // ------------------------------------------------------------ Worker

    private async Task WorkerAsync()
    {
        await foreach (var (step, folder, key) in _queue.Reader.ReadAllAsync())
        {
            // A newer request for the same step in the meantime? Then skip this one.
            if (!_latestRequest.TryGetValue(step.Id, out var latest) || latest != key) continue;

            try
            {
                var source = GetCachedSource(FullPath(folder, step.ImageFile));
                using var rendered = StepImageRenderer.Render(source, step);
                var thumbnail = ToThumbnail(rendered);
                ThumbnailReady?.Invoke(step.Id, thumbnail);
            }
            catch (Exception ex)
            {
                Log.Error($"Thumbnail for step {step.Id} failed", ex);
            }
        }
    }

    private Bitmap GetCachedSource(string path)
    {
        if (_sourceCache.TryGetValue(path, out var cached)) return cached;

        var bitmap = LoadBitmap(path);
        _sourceCache[path] = bitmap;
        _sourceOrder.Enqueue(path);
        while (_sourceOrder.Count > 3)
        {
            string old = _sourceOrder.Dequeue();
            if (_sourceCache.Remove(old, out var removed)) removed.Dispose();
        }
        return bitmap;
    }

    private static BitmapSource ToThumbnail(Bitmap rendered)
    {
        int width = Math.Min(ThumbnailWidth, rendered.Width);
        int height = Math.Max(1, (int)Math.Round(rendered.Height * (width / (double)rendered.Width)));

        using var small = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(rendered, 0, 0, width, height);
        }

        var data = small.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null,
                data.Scan0, data.Stride * height, data.Stride);
            source.Freeze();
            return source;
        }
        finally
        {
            small.UnlockBits(data);
        }
    }

    internal static Bitmap LoadBitmap(string path)
    {
        // GDI+ locks files while the bitmap lives – hence via a copy in memory.
        using var stream = new MemoryStream(File.ReadAllBytes(path));
        using var temp = new Bitmap(stream);
        return new Bitmap(temp);
    }

    internal static string FullPath(string folder, string relative) =>
        Path.Combine(folder, relative.Replace('/', Path.DirectorySeparatorChar));

    private static StepData Clone(StepData step) =>
        JsonSerializer.Deserialize<StepData>(JsonSerializer.Serialize(step, CompactJson), CompactJson)!;

    public void Dispose()
    {
        _queue.Writer.TryComplete();
        try { _worker.Wait(TimeSpan.FromSeconds(2)); } catch { /* beim Beenden egal */ }
        foreach (var bitmap in _sourceCache.Values) bitmap.Dispose();
        _sourceCache.Clear();
    }
}
