using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Threading.Channels;
using StepTrail.Models;

namespace StepTrail.Services;

public sealed record RecordingResult(GuideProject Project, string Folder);

/// <summary>
/// Controls a recording. A three-stage pipeline so input is never delayed:
///
///   Hook thread  ──(channel 1)──▶  Capture task  ──(channel 2)──▶  Processing task
///   copy only                       screenshot (BitBlt),             await UIA result, text,
///                                   start UIA query,                 marker, PNG, JSON
///                                   combine keys
///
/// All events (<see cref="StepAdded"/> etc.) arrive on a background thread.
/// </summary>
public sealed class RecordingService : IDisposable
{
    // ---- Stage 1: events from the hook ----
    private abstract record HookEvent;
    private sealed record ClickEvent(RawClick Click, bool IsDoubleClickUpgrade) : HookEvent;
    private sealed record KeyEvent(RawKey Key) : HookEvent;
    /// <summary>Finish the collected keyboard input as a step now (pause/stop).</summary>
    private sealed record FlushEvent : HookEvent;

    // ---- Stage 2: work for processing ----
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
    private bool _lastQueuedWasLeftClick; // used only in the capture task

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
    /// Starts a recording. With <paramref name="appendTo"/> and <paramref name="folder"/>, new steps are
    /// appended to an existing guide ("Continue recording"); the project object then belongs to the service
    /// (the caller passes a copy).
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
                Title = $"Guide from {DateTime.Now:yyyy-MM-dd HH:mm}",
                CreatedAt = DateTime.Now,
            };
        }

        // Multiple writers: hook thread (clicks/keys) and UI thread (flush on pause/stop).
        _events = Channel.CreateUnbounded<HookEvent>(new UnboundedChannelOptions { SingleReader = true });

        // Bounded so bursts of clicks don't pile up any number of bitmaps in memory.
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
        Log.Info($"Recording started: {_folder} (keyboard: {_settings.Current.RecordKeyboard})");
    }

    public void Pause()
    {
        if (_state != RecordingState.Recording) return;
        _hook.Stop(); // hooks are only active while actually recording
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
        _state = RecordingState.Idle; // discard further hook events immediately
        _events?.Writer.TryWrite(new FlushEvent());
        _events?.Writer.TryComplete();

        try
        {
            if (_captureTask is not null) await _captureTask.ConfigureAwait(false);
            if (_processTask is not null) await _processTask.ConfigureAwait(false);
            _storage.Save(_project, _folder);
            Log.Info($"Recording finished: {_project.Steps.Count} steps. Hook: {_hook.ReceivedClicks} clicks received, " +
                     $"{_hook.IgnoredOwnClicks} on own windows ignored.");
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

    // ------------------------------------------------------------ Hook thread
    // Only classify and write to the queue – no I/O, no UIA, no logging.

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

    // ------------------------------------------------------------ Stage 2: capture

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
        Log.Info($"Click {click.Button} at {click.X},{click.Y} (double-click upgrade: {ev.IsDoubleClickUpgrade})");

        // Text typed before this click becomes a step of its own (the screenshot shows the typed text).
        bool hadKeyboard = await FlushKeyboardAsync(writer).ConfigureAwait(false);

        // Second click of a double click: upgrade the previous step instead of creating a new one –
        // but only if the previous step really was a left click.
        if (ev.IsDoubleClickUpgrade && !hadKeyboard && _lastQueuedWasLeftClick)
        {
            _lastQueuedWasLeftClick = false;
            await writer.WriteAsync(new DoubleClickUpgradeWork()).ConfigureAwait(false);
            return;
        }

        // Start the UIA query first (runs in parallel), since the element can disappear after the click (menus).
        var elementTask = _automation.GetElementAtAsync(click.X, click.Y);
        var frame = _capture.Capture(click, _settings.Current.CaptureMode);
        _lastQueuedWasLeftClick = click.Button == MouseButtonKind.Left;
        await writer.WriteAsync(new ClickWork(click, frame, elementTask)).ConfigureAwait(false);
    }

    /// <returns>true if a keyboard step was created.</returns>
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

    // ------------------------------------------------------------ Stage 3: processing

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
                // Field can't be checked (timeout/error): better store nothing than accidentally a password.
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

            draft.Text.Clear(); // don't keep input in memory longer than needed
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

    // ------------------------------------------------------------ Helpers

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
        // File names by id so later reordering doesn't require renaming.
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

    /// <summary>Our own (configurable) hotkeys don't end up as key presses in the guide.</summary>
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
    /// An element rectangle is only usable as a marker if it is small enough (not a whole window),
    /// lies inside the image and – for clicks – contains the click point.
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

    /// <summary>Save the intermediate state after every step so nothing is lost in a crash.</summary>
    private void SaveProjectSafely()
    {
        try
        {
            _storage.Save(_project!, _folder!);
        }
        catch (Exception ex)
        {
            Log.Error("Saving the intermediate state failed", ex);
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
        // GDI+ locks files while the bitmap lives – hence via a copy in memory.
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
        Log.Error("Error in the recording pipeline", ex);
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
            // When the app exits: save the intermediate state without waiting for pending images.
            _events?.Writer.TryComplete();
            if (_project is not null && _folder is not null) SaveProjectSafely();
        }
    }
}
