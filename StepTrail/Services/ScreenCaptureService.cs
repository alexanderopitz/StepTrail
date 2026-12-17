using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using StepTrail.Models;
using static StepTrail.Interop.NativeMethods;

namespace StepTrail.Services;

/// <summary>Ein aufgenommener Screenshot samt Kontext. Muss disposed werden (GDI-Bitmap).</summary>
internal sealed class CapturedFrame(Bitmap image, RECT bounds, string windowTitle, uint processId) : IDisposable
{
    public Bitmap Image { get; } = image;

    /// <summary>Aufgenommener Bereich in Bildschirmpixeln.</summary>
    public RECT Bounds { get; } = bounds;

    public string WindowTitle { get; } = windowTitle;
    public uint ProcessId { get; } = processId;

    public void Dispose() => Image.Dispose();
}

/// <summary>
/// Erstellt Screenshots per GDI (BitBlt). Fenster mit WDA_EXCLUDEFROMCAPTURE
/// (unser Aufnahme-Overlay) erscheinen dabei nicht im Bild.
/// </summary>
public sealed class ScreenCaptureService
{
    /// <summary>Screenshot zu einem Klick: Monitor unter dem Klick bzw. angeklicktes Fenster.</summary>
    internal CapturedFrame Capture(RawClick click, CaptureMode mode) => Capture(click.X, click.Y, click.RootWindow, mode);

    /// <summary>
    /// Screenshot zu einem Fenster ohne Klickpunkt (Tastatureingaben): Monitor, auf dem das Fenster
    /// überwiegend liegt, bzw. das Fenster selbst.
    /// </summary>
    internal CapturedFrame CaptureForWindow(IntPtr window, CaptureMode mode)
    {
        int x, y;
        if (TryGetWindowBounds(window, out var r))
        {
            x = r.Left + r.Width / 2;
            y = r.Top + r.Height / 2;
        }
        else
        {
            GetCursorPos(out var p);
            x = p.X;
            y = p.Y;
        }
        return Capture(x, y, window, mode);
    }

    private static CapturedFrame Capture(int x, int y, IntPtr rootWindow, CaptureMode mode)
    {
        RECT bounds = mode == CaptureMode.ActiveWindow && TryGetWindowBounds(rootWindow, out var windowBounds)
            ? windowBounds
            : GetMonitorBounds(x, y);

        bounds = ClipToVirtualScreen(bounds);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            bounds = GetMonitorBounds(x, y);

        var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        try
        {
            CopyFromScreen(bitmap, bounds);
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }

        string title = GetWindowTitle(rootWindow);
        GetWindowThreadProcessId(rootWindow, out uint pid);
        return new CapturedFrame(bitmap, bounds, title, pid);
    }

    /// <summary>
    /// BitBlt direkt über GDI. Graphics.CopyFromScreen lehnt die Kombination
    /// SourceCopy | CaptureBlt mit einer Enum-Prüfung ab, deshalb der eigene Aufruf.
    /// CAPTUREBLT nimmt auch Layered Windows (Menüs, Tooltips) mit auf.
    /// </summary>
    private static void CopyFromScreen(Bitmap target, RECT bounds)
    {
        IntPtr screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) throw new InvalidOperationException("Bildschirm-DC nicht verfügbar.");
        try
        {
            using var g = Graphics.FromImage(target);
            IntPtr targetDc = g.GetHdc();
            try
            {
                if (!BitBlt(targetDc, 0, 0, bounds.Width, bounds.Height, screenDc, bounds.Left, bounds.Top, SRCCOPY | CAPTUREBLT))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "BitBlt fehlgeschlagen.");
            }
            finally
            {
                g.ReleaseHdc(targetDc);
            }
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static RECT GetMonitorBounds(int x, int y)
    {
        var monitor = MonitorFromPoint(new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
            return info.rcMonitor;

        // Notfall: gesamter virtueller Desktop
        return VirtualScreen();
    }

    private static bool TryGetWindowBounds(IntPtr hwnd, out RECT rect)
    {
        rect = default;
        if (hwnd == IntPtr.Zero || hwnd == GetShellWindow()) return false;

        // Desktop und Taskleiste: lieber den ganzen Monitor nehmen.
        string cls = GetWindowClassName(hwnd);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;

        // DWM-Rahmen liefert die sichtbaren Grenzen ohne unsichtbaren Resize-Rand.
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out rect, Marshal.SizeOf<RECT>()) == 0
            && rect.Width > 0 && rect.Height > 0)
            return true;

        return GetWindowRect(hwnd, out rect) && rect.Width > 0 && rect.Height > 0;
    }

    private static RECT VirtualScreen()
    {
        int x = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int y = GetSystemMetrics(SM_YVIRTUALSCREEN);
        return new RECT
        {
            Left = x,
            Top = y,
            Right = x + GetSystemMetrics(SM_CXVIRTUALSCREEN),
            Bottom = y + GetSystemMetrics(SM_CYVIRTUALSCREEN),
        };
    }

    private static RECT ClipToVirtualScreen(RECT r)
    {
        var v = VirtualScreen();
        return new RECT
        {
            Left = Math.Max(r.Left, v.Left),
            Top = Math.Max(r.Top, v.Top),
            Right = Math.Min(r.Right, v.Right),
            Bottom = Math.Min(r.Bottom, v.Bottom),
        };
    }
}
