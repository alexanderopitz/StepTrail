using StepTrail.Models;
using static StepTrail.Interop.NativeMethods;

namespace StepTrail.Services;

/// <summary>
/// Der Low-Level-Hook liefert keine WM_LBUTTONDBLCLK-Nachrichten, nur zwei einzelne
/// WM_LBUTTONDOWN. Diese Klasse erkennt den zweiten Klick eines Doppelklicks anhand
/// der Systemeinstellungen (Doppelklickzeit und -toleranzbereich).
/// Der zweite Klick erzeugt keinen neuen Schritt, sondern wertet den vorherigen auf.
/// </summary>
internal sealed class DoubleClickDetector
{
    private readonly uint _maxIntervalMs = GetDoubleClickTime();
    private readonly int _maxDx = Math.Max(1, GetSystemMetrics(SM_CXDOUBLECLK) / 2);
    private readonly int _maxDy = Math.Max(1, GetSystemMetrics(SM_CYDOUBLECLK) / 2);
    private RawClick? _last;

    /// <summary>true, wenn <paramref name="click"/> der zweite Klick eines Doppelklicks ist.</summary>
    public bool IsSecondClickOfDouble(in RawClick click)
    {
        if (click.Button == MouseButtonKind.Left
            && _last is { } last
            && last.Button == MouseButtonKind.Left
            && unchecked(click.Tick - last.Tick) <= _maxIntervalMs
            && Math.Abs(click.X - last.X) <= _maxDx
            && Math.Abs(click.Y - last.Y) <= _maxDy)
        {
            // Zurücksetzen, damit ein dritter Klick wieder als neuer Klick zählt.
            _last = null;
            return true;
        }

        _last = click;
        return false;
    }

    public void Reset() => _last = null;
}
