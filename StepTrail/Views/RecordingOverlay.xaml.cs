using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using static StepTrail.Interop.NativeMethods;

namespace StepTrail.Views;

/// <summary>
/// Small, always visible recording window. It doesn't appear on screenshots itself
/// (WDA_EXCLUDEFROMCAPTURE) and doesn't steal the focus when clicked (WS_EX_NOACTIVATE),
/// so the recorded application stays active.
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

        // Windows 10 2004+: hide completely from captures.
        // Older versions only know WDA_MONITOR (the window then appears black).
        if (!SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE))
            SetWindowDisplayAffinity(hwnd, WDA_MONITOR);

        long exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, exStyle | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
    }

    public void ShowAtTopCenter()
    {
        Show();
        UpdateLayout();
        var area = SystemParameters.WorkArea; // primary monitor, in DIPs
        Left = area.Left + (area.Width - ActualWidth) / 2;
        Top = area.Top + 12;
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Make the window draggable (click on an empty area)
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }
}
