using System.Windows;
using System.Windows.Threading;
using StepTrail.Services;
using StepTrail.ViewModels;
using StepTrail.Views;

namespace StepTrail;

/// <summary>
/// Entry point. Dependencies are wired up by hand here
/// (deliberately without a DI container – clearer for a project of this size).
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
            Log.Error("Unhandled error (application is terminating)", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Unobserved error in a background task", args.Exception);
            args.SetObserved();
        };

        string? argument = e.Args.Length > 0 ? e.Args[0] : null;

        // Is StepTrail already running? Then hand the file over to it and exit.
        _instance = new SingleInstance();
        if (!_instance.IsFirstInstance)
        {
            SingleInstance.SendToFirstInstance(argument is null ? null : Path.GetFullPath(argument));
            Shutdown();
            return;
        }

        Log.Info($"StepTrail {typeof(App).Assembly.GetName().Version} started");

        var settings = new SettingsService();
        settings.Load();
        ThemeService.Apply(settings.Current.Theme);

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

        // Double-click on a .stepguide file or "StepTrail.exe file.stepguide"
        if (argument is not null && (File.Exists(argument) || Directory.Exists(argument)))
            viewModel.OpenPath(argument);

        // Check for updates in the background – delayed so it doesn't slow down startup.
        _ = Dispatcher.InvokeAsync(viewModel.CheckForUpdatesOnStartupAsync, DispatcherPriority.ApplicationIdle);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Always remove the hooks again.
        ThemeService.Stop();
        _recording?.Dispose();
        _inputHook?.Dispose();
        _automation?.Dispose();
        _instance?.Dispose();
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled error on the UI thread", e.Exception);
        MessageBox.Show($"Unexpected error:\n\n{e.Exception.Message}\n\nDetails are in the log (Settings → About).",
            "StepTrail", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
