using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using StepTrail.Models;
using static StepTrail.Interop.NativeMethods;

namespace StepTrail.Services;

/// <summary>A captured screenshot with context. Must be disposed (GDI bitmap).</summary>
internal sealed class CapturedFrame(Bitmap image, RECT bounds, string windowTitle, uint processId) : IDisposable
{
    public Bitmap Image { get; } = image;

    /// <summary>Captured area in screen pixels.</summary>
    public RECT Bounds { get; } = bounds;

    public string WindowTitle { get; } = windowTitle;
    public uint ProcessId { get; } = processId;

    public void Dispose() => Image.Dispose();
}

/// <summary>
/// Takes screenshots via GDI (BitBlt). Windows with WDA_EXCLUDEFROMCAPTURE
/// (our recording overlay) don't appear in the image.
/// </summary>
public sealed class ScreenCaptureService
{
    /// <summary>Screenshot for a click: the monitor under the click or the clicked window.</summary>
    internal CapturedFrame Capture(RawClick click, CaptureMode mode) => Capture(click.X, click.Y, click.RootWindow, mode);

    /// <summary>
    /// Screenshot for a window without a click point (keyboard input): the monitor the window
    /// mostly lies on, or the window itself.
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
    /// BitBlt directly via GDI. Graphics.CopyFromScreen rejects the combination
    /// SourceCopy | CaptureBlt with an enum check, hence the own call.
    /// CAPTUREBLT also includes layered windows (menus, tooltips).
    /// </summary>
    private static void CopyFromScreen(Bitmap target, RECT bounds)
    {
        IntPtr screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) throw new InvalidOperationException("Screen DC not available.");
        try
        {
            using var g = Graphics.FromImage(target);
            IntPtr targetDc = g.GetHdc();
            try
            {
                if (!BitBlt(targetDc, 0, 0, bounds.Width, bounds.Height, screenDc, bounds.Left, bounds.Top, SRCCOPY | CAPTUREBLT))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "BitBlt failed.");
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

        // Fallback: the entire virtual desktop
        return VirtualScreen();
    }

    private static bool TryGetWindowBounds(IntPtr hwnd, out RECT rect)
    {
        rect = default;
        if (hwnd == IntPtr.Zero || hwnd == GetShellWindow()) return false;

        // Desktop and taskbar: rather take the whole monitor.
        string cls = GetWindowClassName(hwnd);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;

        // The DWM frame gives the visible bounds without the invisible resize border.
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
