using System.Windows;
using System.Windows.Threading;
using StepTrail.Services;
using StepTrail.ViewModels;
using StepTrail.Views;

namespace StepTrail;

/// <summary>
/// Einstiegspunkt. Die Abhängigkeiten werden hier von Hand verdrahtet
/// (bewusst ohne DI-Container – für diese Projektgröße übersichtlicher).
/// </summary>
public partial class App : Application
{
    private SingleInstance? _instance;
    private InputHookService? _inputHook;
    private UiAutomationService? _automation;
    private RecordingService? _recording;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Error("Unbehandelter Fehler (Programm wird beendet)", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Unbeobachteter Fehler in einer Hintergrundaufgabe", args.Exception);
            args.SetObserved();
        };

        string? argument = e.Args.Length > 0 ? e.Args[0] : null;

        // Läuft StepTrail schon? Dann Datei dorthin übergeben und beenden.
        _instance = new SingleInstance();
        if (!_instance.IsFirstInstance)
        {
            SingleInstance.SendToFirstInstance(argument is null ? null : Path.GetFullPath(argument));
            Shutdown();
            return;
        }

        Log.Info($"StepTrail {typeof(App).Assembly.GetName().Version} gestartet");

        var settings = new SettingsService();
        settings.Load();

        var storage = new ProjectStorage();
        _inputHook = new InputHookService();
        _automation = new UiAutomationService();
        _recording = new RecordingService(_inputHook, new ScreenCaptureService(), _automation, storage, settings);

        var window = new MainWindow();
        var viewModel = new MainViewModel(_recording, settings, storage, dialogs: window);
        window.Attach(viewModel);
        window.ApplySavedBounds(viewModel.MainWindowBounds);

        MainWindow = window;
        window.Show();

        _instance.Listen(message => Dispatcher.BeginInvoke(() =>
        {
            window.BringToFront();
            if (message.Length > 0 && (File.Exists(message) || Directory.Exists(message)))
                viewModel.OpenPath(message);
        }));

        // Doppelklick auf eine .stepguide-Datei bzw. „StepTrail.exe datei.stepguide“
        if (argument is not null && (File.Exists(argument) || Directory.Exists(argument)))
            viewModel.OpenPath(argument);

        // Im Hintergrund nach Updates suchen – verzögert, damit der Start nicht gebremst wird.
        _ = Dispatcher.InvokeAsync(viewModel.CheckForUpdatesOnStartupAsync, DispatcherPriority.ApplicationIdle);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Hook unbedingt wieder entfernen.
        _recording?.Dispose();
        _inputHook?.Dispose();
        _automation?.Dispose();
        _instance?.Dispose();
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unbehandelter Fehler im UI-Thread", e.Exception);
        MessageBox.Show($"Unerwarteter Fehler:\n\n{e.Exception.Message}\n\nDetails stehen im Protokoll (Einstellungen → Info).",
            "StepTrail", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
