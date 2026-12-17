using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using static StepTrail.Interop.NativeMethods;

namespace StepTrail.Views;

/// <summary>
/// Kleines, immer sichtbares Aufnahme-Fenster. Es erscheint selbst nicht auf Screenshots
/// (WDA_EXCLUDEFROMCAPTURE) und stiehlt beim Anklicken nicht den Fokus (WS_EX_NOACTIVATE),
/// damit die aufgenommene Anwendung aktiv bleibt.
/// </summary>
public partial class RecordingOverlay : Window
{
    public RecordingOverlay()
    {
        InitializeComponent();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;

        // Ab Windows 10 2004: komplett aus Aufnahmen ausblenden.
        // Ältere Versionen kennen nur WDA_MONITOR (Fenster erscheint dann schwarz).
        if (!SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE))
            SetWindowDisplayAffinity(hwnd, WDA_MONITOR);

        long exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, exStyle | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
    }

    public void ShowAtTopCenter()
    {
        Show();
        UpdateLayout();
        var area = SystemParameters.WorkArea; // primärer Monitor, in DIPs
        Left = area.Left + (area.Width - ActualWidth) / 2;
        Top = area.Top + 12;
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Fenster verschiebbar machen (Klick auf freie Fläche)
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }
}
