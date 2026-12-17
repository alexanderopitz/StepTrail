using StepTrail.Models;
using static StepTrail.Interop.NativeMethods;

namespace StepTrail.Services;

/// <summary>
/// The low-level hook doesn't deliver WM_LBUTTONDBLCLK messages, only two separate
/// WM_LBUTTONDOWN. This class detects the second click of a double click using
/// the system settings (double-click time and tolerance area).
/// The second click doesn't create a new step but upgrades the previous one.
/// </summary>
internal sealed class DoubleClickDetector
{
    private readonly uint _maxIntervalMs = GetDoubleClickTime();
    private readonly int _maxDx = Math.Max(1, GetSystemMetrics(SM_CXDOUBLECLK) / 2);
    private readonly int _maxDy = Math.Max(1, GetSystemMetrics(SM_CYDOUBLECLK) / 2);
    private RawClick? _last;

    /// <summary>true if <paramref name="click"/> is the second click of a double click.</summary>
    public bool IsSecondClickOfDouble(in RawClick click)
    {
        if (click.Button == MouseButtonKind.Left
            && _last is { } last
            && last.Button == MouseButtonKind.Left
            && unchecked(click.Tick - last.Tick) <= _maxIntervalMs
            && Math.Abs(click.X - last.X) <= _maxDx
            && Math.Abs(click.Y - last.Y) <= _maxDy)
        {
            // Reset so a third click counts as a new click again.
            _last = null;
            return true;
        }

        _last = click;
        return false;
    }

    public void Reset() => _last = null;
}
