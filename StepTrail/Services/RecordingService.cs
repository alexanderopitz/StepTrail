using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Threading.Channels;
using StepTrail.Models;

namespace StepTrail.Services;

public sealed record RecordingResult(GuideProject Project, string Folder);

/// <summary>
/// Steuert eine Aufnahme. Pipeline in drei Stufen, damit Eingaben nie verzögert werden:
///
///   Hook-Thread  ──(Channel 1)──▶  Capture-Task  ──(Channel 2)──▶  Verarbeitungs-Task
///   nur kopieren                    Screenshot (BitBlt),             UIA-Ergebnis abwarten, Text,
///                                   UIA-Abfrage starten,             Markierung, PNG, JSON
///                                   Tasten zusammenfassen
///
/// Alle Ereignisse (<see cref="StepAdded"/> usw.) kommen auf einem Hintergrund-Thread an.
/// </summary>
public sealed class RecordingService : IDisposable
{
    // ---- Stufe 1: Ereignisse vom Hook ----
    private abstract record HookEvent;
    private sealed record ClickEvent(RawClick Click, bool IsDoubleClickUpgrade) : HookEvent;
    private sealed record KeyEvent(RawKey Key) : HookEvent;
    /// <summary>Gesammelte Tastatureingaben jetzt als Schritt abschließen (Pause/Stopp).</summary>
    private sealed record FlushEvent : HookEvent;

    // ---- Stufe 2: Arbeit für die Verarbeitung ----
    private abstract record WorkItem;
    private sealed record ClickWork(RawClick Click, CapturedFrame Frame, Task<UiElementInfo?> Element) : WorkItem;
    private sealed record DoubleClickUpgradeWork : WorkItem;
    private sealed record KeyboardWork(KeyboardBurst Burst, CapturedFrame? Frame) : WorkItem;


    private readonly InputHookService _hook;
    private readonly ScreenCaptureService _capture;
    private readonly UiAutomationService _automation;
    private readonly ProjectStorage _storage;
    private readonly SettingsService _settings;
    private readonly DoubleClickDetector _doubleClick = new();
    private readonly KeyboardAggregator _keyboard;

    private volatile RecordingState _state = RecordingState.Idle;
    private Channel<HookEvent>? _events;
    private Channel<WorkItem>? _work;
    private Task? _captureTask;
    private Task? _processTask;
    private GuideProject? _project;
    private string? _folder;
    private bool _lastQueuedWasLeftClick; // nur im Capture-Task benutzt

    public RecordingService(InputHookService hook, ScreenCaptureService capture, UiAutomationService automation,
        ProjectStorage storage, SettingsService settings)
    {
        _hook = hook;
        _capture = capture;
        _automation = automation;
        _storage = storage;
        _settings = settings;
        _keyboard = new KeyboardAggregator(automation, IsOwnHotkey);
        _hook.Clicked += OnHookClicked;
        _hook.KeyPressed += OnHookKeyPressed;
    }

    public RecordingState State => _state;
    public string? CurrentFolder => _folder;

    public event EventHandler<StepData>? StepAdded;
    public event EventHandler<StepData>? StepUpdated;
    public event EventHandler<RecordingState>? StateChanged;
    public event EventHandler<Exception>? Error;

    /// <summary>
    /// Startet eine Aufnahme. Mit <paramref name="appendTo"/> und <paramref name="folder"/> werden neue Schritte
    /// an eine vorhandene Anleitung angehängt („Weiter aufnehmen“); das Projektobjekt gehört dann dem Service
    /// (der Aufrufer übergibt eine Kopie).
    /// </summary>
    public void Start(GuideProject? appendTo = null, string? folder = null)
    {
        if (_state != RecordingState.Idle) return;

        if (appendTo is not null && folder is not null)
        {
            _folder = folder;
            Directory.CreateDirectory(Path.Combine(folder, ProjectStorage.ImagesFolderName));
            _project = appendTo;
        }
        else
        {
            _folder = _storage.CreateSessionFolder(_settings.Current.GetEffectiveOutputFolder());
            _project = new GuideProject
            {
                Title = $"Anleitung vom {DateTime.Now:dd.MM.yyyy HH:mm}",
                CreatedAt = DateTime.Now,
            };
        }

        // Mehrere Schreiber: Hook-Thread (Klicks/Tasten) und UI-Thread (Flush bei Pause/Stopp).
        _events = Channel.CreateUnbounded<HookEvent>(new UnboundedChannelOptions { SingleReader = true });

        // Begrenzt, damit bei Klick-Salven nicht beliebig viele Bitmaps im Speicher landen.
        _work = Channel.CreateBounded<WorkItem>(new BoundedChannelOptions(16)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait,
        });

        _lastQueuedWasLeftClick = false;
        _captureTask = Task.Run(CaptureLoopAsync);
        _processTask = Task.Run(ProcessLoopAsync);

        StartHook();
        SetState(RecordingState.Recording);
        Log.Info($"Aufnahme gestartet: {_folder} (Tastatur: {_settings.Current.RecordKeyboard})");
    }

    public void Pause()
    {
        if (_state != RecordingState.Recording) return;
        _hook.Stop(); // Hooks nur aktiv, solange wirklich aufgenommen wird
        SetState(RecordingState.Paused);
        _events?.Writer.TryWrite(new FlushEvent());
    }

    public void Resume()
    {
        if (_state != RecordingState.Paused) return;
        StartHook();
        SetState(RecordingState.Recording);
    }

    public async Task<RecordingResult?> StopAsync()
    {
        if (_state == RecordingState.Idle || _project is null || _folder is null) return null;

        _hook.Stop();
        _state = RecordingState.Idle; // weitere Hook-Ereignisse sofort verwerfen
        _events?.Writer.TryWrite(new FlushEvent());
        _events?.Writer.TryComplete();

        try
        {
            if (_captureTask is not null) await _captureTask.ConfigureAwait(false);
            if (_processTask is not null) await _processTask.ConfigureAwait(false);
            _storage.Save(_project, _folder);
            Log.Info($"Aufnahme beendet: {_project.Steps.Count} Schritte. Hook: {_hook.ReceivedClicks} Klicks empfangen, " +
                     $"{_hook.IgnoredOwnClicks} auf eigene Fenster ignoriert.");
        }
        finally
        {
            SetState(RecordingState.Idle);
        }

        return new RecordingResult(_project, _folder);
    }

    private void StartHook()
    {
        _doubleClick.Reset();
        _hook.Start(includeKeyboard: _settings.Current.RecordKeyboard);
    }

    // ------------------------------------------------------------ Hook-Thread
    // Nur klassifizieren und in die Queue schreiben – keine I/O, kein UIA, kein Logging.

    private void OnHookClicked(RawClick click)
    {
        if (_state != RecordingState.Recording) return;
        bool upgrade = _doubleClick.IsSecondClickOfDouble(click);
        _events?.Writer.TryWrite(new ClickEvent(click, upgrade));
    }

    private void OnHookKeyPressed(RawKey key)
    {
        if (_state != RecordingState.Recording) return;
        _events?.Writer.TryWrite(new KeyEvent(key));
    }

    // ------------------------------------------------------------ Stufe 2: Capture

    private async Task CaptureLoopAsync()
    {
        var reader = _events!.Reader;
        var writer = _work!.Writer;
        try
        {
            await foreach (var ev in reader.ReadAllAsync().ConfigureAwait(false))
            {
                try
                {
                    switch (ev)
                    {
                        case KeyEvent k:
                            _keyboard.Add(k.Key);
                            break;

                        case FlushEvent:
                            await FlushKeyboardAsync(writer).ConfigureAwait(false);
                            break;

                        case ClickEvent c:
                            await HandleClickAsync(c, writer).ConfigureAwait(false);
                            break;
                    }
                }
                catch (Exception ex)
                {
                    ReportError(ex);
                }
            }
        }
        finally
        {
            writer.TryComplete();
        }
    }

    private async Task HandleClickAsync(ClickEvent ev, ChannelWriter<WorkItem> writer)
    {
        var click = ev.Click;
        Log.Info($"Klick {click.Button} bei {click.X},{click.Y} (Doppelklick-Aufwertung: {ev.IsDoubleClickUpgrade})");

        // Getippter Text vor diesem Klick wird zu einem eigenen Schritt (Screenshot zeigt den eingegebenen Text).
        bool hadKeyboard = await FlushKeyboardAsync(writer).ConfigureAwait(false);

        // Zweiter Klick eines Doppelklicks: vorherigen Schritt aufwerten statt neuen anlegen –
        // aber nur, wenn der vorherige Schritt wirklich ein Linksklick war.
        if (ev.IsDoubleClickUpgrade && !hadKeyboard && _lastQueuedWasLeftClick)
        {
            _lastQueuedWasLeftClick = false;
            await writer.WriteAsync(new DoubleClickUpgradeWork()).ConfigureAwait(false);
            return;
        }

        // UIA-Abfrage zuerst starten (läuft parallel), denn das Element kann nach dem Klick verschwinden (Menüs).
        var elementTask = _automation.GetElementAtAsync(click.X, click.Y);
        var frame = _capture.Capture(click, _settings.Current.CaptureMode);
        _lastQueuedWasLeftClick = click.Button == MouseButtonKind.Left;
        await writer.WriteAsync(new ClickWork(click, frame, elementTask)).ConfigureAwait(false);
    }

    /// <returns>true, wenn ein Tastatur-Schritt erzeugt wurde.</returns>
    private async Task<bool> FlushKeyboardAsync(ChannelWriter<WorkItem> writer)
    {
        var burst = _keyboard.TakeBurst();
        if (burst is null) return false;

        CapturedFrame? frame = null;
        try
        {
            frame = _capture.CaptureForWindow(burst.ForegroundWindow, _settings.Current.CaptureMode);
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }

        _lastQueuedWasLeftClick = false;
        await writer.WriteAsync(new KeyboardWork(burst, frame)).ConfigureAwait(false);
        return true;
    }

    // ------------------------------------------------------------ Stufe 3: Verarbeitung

    private async Task ProcessLoopAsync()
    {
        await foreach (var work in _work!.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                switch (work)
                {
                    case ClickWork c:
                        using (c.Frame)
                            await CreateClickStepAsync(c).ConfigureAwait(false);
                        break;

                    case DoubleClickUpgradeWork:
                        UpgradeLastStepToDoubleClick();
                        break;

                    case KeyboardWork k:
                        using (k.Frame)
                            await CreateKeyboardStepAsync(k).ConfigureAwait(false);
                        break;
                }
            }
            catch (Exception ex)
            {
                ReportError(ex);
            }
        }
    }

    private async Task CreateClickStepAsync(ClickWork work)
    {
        var settings = _settings.Current;
        var frame = work.Frame;
        var click = work.Click;
        int x = click.X - frame.Bounds.Left;
        int y = click.Y - frame.Bounds.Top;

        var element = await work.Element.ConfigureAwait(false);

        var step = NewStep(frame, click.Timestamp);
        step.Kind = click.Button == MouseButtonKind.Right ? StepKind.RightClick : StepKind.LeftClick;
        step.ClickPoint = new PixelPoint(x, y);
        step.Element = element;

        var elementRect = ToImageRect(element?.ScreenBounds, frame);
        step.Marker = settings.HighlightElement && elementRect is not null && IsUsefulHighlight(elementRect, frame, x, y)
            ? MarkerData.AroundRect(elementRect, settings.MarkerColor, settings.MarkerThickness)
            : MarkerData.AroundPoint(x, y, settings.MarkerSize, settings.MarkerShape, settings.MarkerColor, settings.MarkerThickness);
        ApplyAutoCrop(step);

        step.Text = StepTextBuilder.Build(step);
        SaveImages(step, frame);
        AddStep(step);
    }

    private async Task CreateKeyboardStepAsync(KeyboardWork work)
    {
        var segments = new List<KeySegment>();
        UiElementInfo? field = null;

        foreach (var draft in work.Burst.Segments)
        {
            if (draft.Kind == KeySegmentKind.Key)
            {
                segments.Add(new KeySegment { Kind = KeySegmentKind.Key, Value = draft.KeyName, Count = draft.Count });
                continue;
            }

            var focus = draft.Focus is null ? null : await draft.Focus.ConfigureAwait(false);
            field ??= focus;

            KeySegment segment;
            if (focus is null)
            {
                // Feld nicht prüfbar (Timeout/Fehler): lieber nichts speichern als versehentlich ein Passwort.
                segment = new KeySegment { Kind = KeySegmentKind.Hidden };
            }
            else if (focus.IsPassword)
            {
                segment = new KeySegment { Kind = KeySegmentKind.Password, FieldName = NullIfEmpty(focus.Name) };
            }
            else
            {
                segment = new KeySegment
                {
                    Kind = KeySegmentKind.Text,
                    Value = draft.Text.ToString(),
                    FieldName = NullIfEmpty(focus.Name),
                };
            }

            draft.Text.Clear(); // Eingaben nicht länger als nötig im Speicher halten
            segments.Add(segment);
        }

        if (segments.Count == 0) return;

        var step = work.Frame is not null
            ? NewStep(work.Frame, work.Burst.Timestamp)
            : new StepData
            {
                Timestamp = work.Burst.Timestamp,
                WindowTitle = Interop.NativeMethods.GetWindowTitle(work.Burst.ForegroundWindow),
            };
        step.Kind = StepKind.KeyboardInput;
        step.Element = field;
        step.KeySegments = segments;

        if (work.Frame is not null)
        {
            var rect = ToImageRect(field?.ScreenBounds, work.Frame);
            if (rect is not null && IsUsefulHighlight(rect, work.Frame, null, null))
                step.Marker = MarkerData.AroundRect(rect, _settings.Current.MarkerColor, _settings.Current.MarkerThickness);
            ApplyAutoCrop(step);
        }

        step.Text = StepTextBuilder.Build(step);
        if (work.Frame is not null) SaveImages(step, work.Frame);
        AddStep(step);
    }

    private void UpgradeLastStepToDoubleClick()
    {
        var last = _project!.Steps.LastOrDefault();
        if (last is null || last.Kind != StepKind.LeftClick) return;

        last.Kind = StepKind.DoubleClick;
        last.Text = StepTextBuilder.Build(last);

        using (var original = LoadBitmapWithoutLock(GetFullPath(last.ImageFile)))
        using (var preview = StepImageRenderer.Render(original, last))
            SaveAtomically(preview, GetFullPath(last.PreviewFile));

        SaveProjectSafely();
        StepUpdated?.Invoke(this, last);
    }

    // ------------------------------------------------------------ Helfer

    private StepData NewStep(CapturedFrame frame, DateTime timestamp)
    {
        var step = new StepData
        {
            Timestamp = timestamp,
            ImageWidth = frame.Image.Width,
            ImageHeight = frame.Image.Height,
            ScreenBounds = new PixelRect(frame.Bounds.Left, frame.Bounds.Top, frame.Bounds.Width, frame.Bounds.Height),
            WindowTitle = frame.WindowTitle,
            ProcessName = GetProcessName(frame.ProcessId),
        };
        // Dateinamen über die Id, damit späteres Umsortieren keine Umbenennungen erfordert.
        step.ImageFile = $"{ProjectStorage.ImagesFolderName}/{step.Id:N}.png";
        step.PreviewFile = $"{ProjectStorage.ImagesFolderName}/{step.Id:N}_preview.png";
        return step;
    }

    private void SaveImages(StepData step, CapturedFrame frame)
    {
        frame.Image.Save(GetFullPath(step.ImageFile), ImageFormat.Png);
        using var preview = StepImageRenderer.Render(frame.Image, step);
        SaveAtomically(preview, GetFullPath(step.PreviewFile));
    }

    private void AddStep(StepData step)
    {
        step.Number = _project!.Steps.Count + 1;
        _project.Steps.Add(step);
        SaveProjectSafely();
        StepAdded?.Invoke(this, step);
    }

    /// <summary>Eigene (einstellbare) Hotkeys landen nicht als Tastendruck in der Anleitung.</summary>
    private bool IsOwnHotkey(string shortcut)
    {
        var s = _settings.Current;
        return shortcut == s.HotkeyStartStop?.DisplayText || shortcut == s.HotkeyPause?.DisplayText;
    }

    private void ApplyAutoCrop(StepData step)
    {
        var s = _settings.Current;
        if (s.AutoCrop) step.Crop = CropHelper.AroundClick(step, s.AutoCropWidth, s.AutoCropHeight);
    }

    private static PixelRect? ToImageRect(PixelRect? screen, CapturedFrame frame) =>
        screen is null ? null : new PixelRect(screen.X - frame.Bounds.Left, screen.Y - frame.Bounds.Top, screen.Width, screen.Height);

    /// <summary>
    /// Ein Element-Rechteck taugt nur dann als Markierung, wenn es klein genug ist (kein ganzes Fenster),
    /// im Bild liegt und – bei Klicks – die Klickstelle enthält.
    /// </summary>
    private static bool IsUsefulHighlight(PixelRect r, CapturedFrame frame, int? clickX, int? clickY)
    {
        int w = frame.Image.Width, h = frame.Image.Height;
        if (r.Width < 8 || r.Height < 8) return false;
        if ((long)r.Width * r.Height > (long)w * h / 5) return false;
        if (r.Width > w * 0.8 || r.Height > h * 0.8) return false;
        if (r.X + r.Width < 0 || r.Y + r.Height < 0 || r.X > w || r.Y > h) return false;

        if (clickX is { } cx && clickY is { } cy)
        {
            const int tolerance = 4;
            if (cx < r.X - tolerance || cx > r.X + r.Width + tolerance || cy < r.Y - tolerance || cy > r.Y + r.Height + tolerance)
                return false;
        }
        return true;
    }

    /// <summary>Zwischenstand nach jedem Schritt sichern, damit bei einem Absturz nichts verloren geht.</summary>
    private void SaveProjectSafely()
    {
        try
        {
            _storage.Save(_project!, _folder!);
        }
        catch (Exception ex)
        {
            Log.Error("Zwischenspeichern fehlgeschlagen", ex);
        }
    }

    private string GetFullPath(string relative) =>
        Path.Combine(_folder!, relative.Replace('/', Path.DirectorySeparatorChar));

    private static void SaveAtomically(Bitmap bitmap, string path)
    {
        string temp = path + ".tmp";
        bitmap.Save(temp, ImageFormat.Png);
        File.Move(temp, path, overwrite: true);
    }

    private static Bitmap LoadBitmapWithoutLock(string path)
    {
        // GDI+ sperrt Dateien, solange die Bitmap lebt – daher über eine Kopie im Speicher.
        using var stream = new MemoryStream(File.ReadAllBytes(path));
        using var temp = new Bitmap(stream);
        return new Bitmap(temp);
    }

    private static string GetProcessName(uint pid)
    {
        if (pid == 0) return string.Empty;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private void ReportError(Exception ex)
    {
        Log.Error("Fehler in der Aufnahme-Pipeline", ex);
        Error?.Invoke(this, ex);
    }

    private void SetState(RecordingState state)
    {
        _state = state;
        StateChanged?.Invoke(this, state);
    }

    public void Dispose()
    {
        _hook.Clicked -= OnHookClicked;
        _hook.KeyPressed -= OnHookKeyPressed;
        _hook.Stop();
        if (_state != RecordingState.Idle)
        {
            // Beim Beenden der App: Zwischenstand speichern, ohne auf ausstehende Bilder zu warten.
            _events?.Writer.TryComplete();
            if (_project is not null && _folder is not null) SaveProjectSafely();
        }
    }
}
