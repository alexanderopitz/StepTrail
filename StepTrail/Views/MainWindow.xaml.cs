using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using StepTrail.Models;
using StepTrail.Services;
using StepTrail.ViewModels;

namespace StepTrail.Views;

public partial class MainWindow : Window, IDialogService
{
    private const int HotkeyStartStop = 1;
    private const int HotkeyPause = 2;
    private const string DragFormat = "StepTrail.Step";

    private readonly HotkeyService _hotkeys = new();
    private RecordingOverlay? _overlay;
    private bool _closeAfterStop;
    private bool _closeConfirmed;

    // Drag & Drop in der Schrittliste
    private Point _dragStartPoint;
    private StepViewModel? _dragCandidate;

    public MainWindow()
    {
        InitializeComponent();
    }

    public MainViewModel ViewModel => (MainViewModel)DataContext;

    public void Attach(MainViewModel viewModel)
    {
        DataContext = viewModel;
        viewModel.RecordingStarted += OnRecordingStarted;
        viewModel.RecordingStopped += OnRecordingStopped;
        viewModel.ShutdownRequested += (_, _) =>
        {
            // Projekt ist bereits geschlossen (InstallUpdate), keine weitere Rückfrage.
            _closeConfirmed = true;
            Close();
        };
        viewModel.Editor.TextEditRequested += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            AnnotationTextBox.Focus();
            AnnotationTextBox.SelectAll();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _hotkeys.Attach(this);
        RegisterHotkeys(showDialogOnFailure: false);
    }

    /// <summary>Globale Kürzel (neu) registrieren. Belegte Kombinationen werden gemeldet.</summary>
    private void RegisterHotkeys(bool showDialogOnFailure)
    {
        var failed = new List<string>();
        if (!_hotkeys.Register(HotkeyStartStop, ViewModel.HotkeyStartStop, async () => await ViewModel.ToggleStartStopAsync()))
            failed.Add(ViewModel.StartStopHotkeyText);
        if (!_hotkeys.Register(HotkeyPause, ViewModel.HotkeyPause, () =>
            {
                if (ViewModel.TogglePauseCommand.CanExecute(null)) ViewModel.TogglePauseCommand.Execute(null);
            }))
            failed.Add(ViewModel.PauseHotkeyText);

        if (failed.Count == 0) return;
        string message = $"Diese Tastenkürzel sind bereits von einer anderen Anwendung belegt: {string.Join(", ", failed)}. " +
                         "Bitte in den Einstellungen eine andere Kombination wählen.";
        ViewModel.StatusText = message;
        if (showDialogOnFailure) ShowError(message);
    }

    /// <summary>Von einer zweiten Programminstanz aufgerufen (z. B. Doppelklick auf eine .stepguide-Datei).</summary>
    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();
        Topmost = true;  // zuverlässig nach vorn, auch wenn ein anderes Programm den Fokus hat
        Topmost = false;
        Focus();
    }


    /// <summary>Letzte Fensterposition wiederherstellen – nur, wenn sie noch auf einem vorhandenen Bildschirm liegt.</summary>
    public void ApplySavedBounds(WindowBounds? bounds)
    {
        if (bounds is null || bounds.Width < MinWidth || bounds.Height < MinHeight) return;
        var visible = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var target = new Rect(bounds.Left, bounds.Top, bounds.Width, bounds.Height);
        var overlap = Rect.Intersect(visible, target);
        if (overlap.IsEmpty || overlap.Width < 200 || overlap.Height < 150) return;

        WindowStartupLocation = WindowStartupLocation.Manual;
        (Left, Top, Width, Height) = (bounds.Left, bounds.Top, bounds.Width, bounds.Height);
        if (bounds.Maximized) WindowState = WindowState.Maximized;
    }

    // ================================================================ Aufnahme

    private void OnRecordingStarted(object? sender, EventArgs e)
    {
        _overlay ??= new RecordingOverlay { DataContext = ViewModel };
        _overlay.ShowAtTopCenter();
        WindowState = WindowState.Minimized;
    }

    private void OnRecordingStopped(object? sender, EventArgs e)
    {
        _overlay?.Hide();

        if (_closeAfterStop)
        {
            Close();
            return;
        }

        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        // Läuft noch eine Aufnahme: erst sauber beenden und speichern, dann schließen.
        if (ViewModel.IsActive && !_closeAfterStop)
        {
            e.Cancel = true;
            _closeAfterStop = true;
            await ViewModel.StopCommand.ExecuteAsync(null);
            return;
        }

        // Ungespeicherte Änderungen? (Nach Aufnahme-Stopp ist das Projekt frisch gespeichert.)
        if (!_closeConfirmed)
        {
            if (!ViewModel.CloseProject())
            {
                e.Cancel = true;
                _closeAfterStop = false;
                return;
            }
            _closeConfirmed = true;
        }

        // Fensterposition merken (RestoreBounds = Größe im nicht maximierten Zustand)
        var r = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (!r.IsEmpty)
            ViewModel.MainWindowBounds = new WindowBounds(r.Left, r.Top, r.Width, r.Height, WindowState == WindowState.Maximized);

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _hotkeys.Dispose();
        _overlay?.Close();
        ViewModel.Dispose();
        base.OnClosed(e);
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        // Während der Eingabe neuer Kürzel dürfen die alten nicht greifen (sonst startet die Aufnahme).
        _hotkeys.UnregisterAll();
        try
        {
            new SettingsWindow { Owner = this, DataContext = ViewModel }.ShowDialog();
        }
        finally
        {
            RegisterHotkeys(showDialogOnFailure: true);
        }
    }

    // ================================================================ Tastatur

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled || Keyboard.FocusedElement is TextBox) return;

        // Werkzeug-Kürzel nur, wenn nicht gerade in einem Textfeld getippt wird.
        if (Keyboard.Modifiers != ModifierKeys.None || !ViewModel.IsEditable) return;
        EditorTool? tool = e.Key switch
        {
            Key.V => EditorTool.Select,
            Key.A => EditorTool.Arrow,
            Key.R => EditorTool.Rectangle,
            Key.T => EditorTool.Text,
            Key.P => EditorTool.Pixelate,
            Key.B => EditorTool.Blackout,
            Key.C => EditorTool.Crop,
            _ => null,
        };
        if (tool is { } t)
        {
            ViewModel.Editor.Tool = t;
            e.Handled = true;
        }
    }

    // ================================================================ Schrittliste

    private void OnStepSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ViewModel.SetSelectedSteps(StepList.SelectedItems.Cast<StepViewModel>());

    private void OnStepListKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Delete && ViewModel.DeleteStepsCommand.CanExecute(null))
        {
            ViewModel.DeleteStepsCommand.Execute(null);
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Alt && key == Key.Up && ViewModel.MoveUpCommand.CanExecute(null))
        {
            ViewModel.MoveUpCommand.Execute(null);
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Alt && key == Key.Down && ViewModel.MoveDownCommand.CanExecute(null))
        {
            ViewModel.MoveDownCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnStepListMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(StepList);
        _dragCandidate = ItemUnder(e.OriginalSource as DependencyObject)?.DataContext as StepViewModel;
    }

    private void OnStepListMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragCandidate is null || !ViewModel.IsEditable) return;
        if (Keyboard.Modifiers != ModifierKeys.None) return; // Strg/Umschalt-Klick = Mehrfachauswahl

        var position = e.GetPosition(StepList);
        if (Math.Abs(position.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(position.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        var step = _dragCandidate;
        _dragCandidate = null;
        DragDrop.DoDragDrop(StepList, new DataObject(DragFormat, step), DragDropEffects.Move);
    }

    private void OnStepListDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnStepListDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DragFormat) is not StepViewModel step) return;

        int oldIndex = ViewModel.Steps.IndexOf(step);
        var targetItem = ItemUnder(e.OriginalSource as DependencyObject);
        int newIndex;
        if (targetItem?.DataContext is StepViewModel target)
        {
            newIndex = ViewModel.Steps.IndexOf(target);
            // Obere Hälfte = davor, untere Hälfte = dahinter einfügen
            bool after = e.GetPosition(targetItem).Y > targetItem.ActualHeight / 2;
            if (after) newIndex++;
            if (oldIndex < newIndex) newIndex--; // Entfernen verschiebt die nachfolgenden Indizes
        }
        else
        {
            newIndex = ViewModel.Steps.Count - 1; // unter den letzten Eintrag gezogen
        }

        ViewModel.MoveStep(step, newIndex);
        StepList.SelectedItem = step;
        e.Handled = true;
    }

    private static ListBoxItem? ItemUnder(DependencyObject? element)
    {
        while (element is not null and not ListBoxItem)
            element = element is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        return element as ListBoxItem;
    }

    // ================================================================ IDialogService

    public string? PickProjectFile(string initialFolder)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Anleitung öffnen",
            Filter = "StepTrail-Anleitungen (*.stepguide; project.json)|*.stepguide;project.json|" +
                     "StepTrail-Datei (*.stepguide)|*.stepguide|Aufnahmeordner (project.json)|project.json",
            InitialDirectory = Directory.Exists(initialFolder) ? initialFolder : null,
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    public string? PickSaveFile(string title, string filter, string defaultFileName, string? initialFolder)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = title,
            Filter = filter,
            FileName = defaultFileName,
            AddExtension = true,
            OverwritePrompt = true,
            InitialDirectory = initialFolder is not null && Directory.Exists(initialFolder) ? initialFolder : null,
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    public string? PickFolder(string title, string? initialFolder)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = title,
            InitialDirectory = initialFolder is not null && Directory.Exists(initialFolder) ? initialFolder : null,
        };
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }

    public bool Confirm(string message) =>
        MessageBox.Show(this, message, "StepTrail", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes)
        == MessageBoxResult.Yes;

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        // Menü unter der Schaltfläche öffnen (ContextMenu erbt den DataContext nicht automatisch).
        var menu = ExportButton.ContextMenu!;
        menu.DataContext = DataContext;
        menu.PlacementTarget = ExportButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnRecentClick(object sender, RoutedEventArgs e)
    {
        // Menü bei jedem Öffnen neu aufbauen: Liste ändert sich mit jedem Öffnen/Speichern.
        var menu = new ContextMenu { PlacementTarget = RecentButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        if (ViewModel.RecentFiles.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "Noch keine Anleitungen geöffnet", IsEnabled = false });
        }
        else
        {
            foreach (var entry in ViewModel.RecentFiles)
                menu.Items.Add(new MenuItem
                {
                    Header = entry.Label,
                    ToolTip = entry.Path,
                    Command = ViewModel.OpenRecentCommand,
                    CommandParameter = entry.Path,
                });
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = "Liste leeren", Command = ViewModel.ClearRecentFilesCommand });
        }
        menu.IsOpen = true;
    }

    public SaveChoice AskSaveChanges(string title)
    {
        var result = MessageBox.Show(this,
            $"Die Anleitung „{title}“ enthält ungespeicherte Änderungen.\n\nJetzt speichern?",
            "StepTrail", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Yes);
        return result switch
        {
            MessageBoxResult.Yes => SaveChoice.Save,
            MessageBoxResult.No => SaveChoice.Discard,
            _ => SaveChoice.Cancel,
        };
    }

    public void ShowError(string message) =>
        MessageBox.Show(this, message, "StepTrail", MessageBoxButton.OK, MessageBoxImage.Warning);
}
