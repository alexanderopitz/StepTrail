namespace StepTrail.Models;

/// <summary>
/// Ein Klick, so wie ihn der Low-Level-Hook liefert. Bewusst ein kleiner Werttyp,
/// damit der Hook-Callback nur kopieren und sofort zurückkehren muss.
/// </summary>
/// <param name="Button">Linke oder rechte Maustaste.</param>
/// <param name="X">Bildschirm-X in physischen Pixeln (virtueller Desktop).</param>
/// <param name="Y">Bildschirm-Y in physischen Pixeln (virtueller Desktop).</param>
/// <param name="Tick">Zeitstempel des Systems in ms (MSLLHOOKSTRUCT.time), für die Doppelklick-Erkennung.</param>
/// <param name="RootWindow">Top-Level-Fenster unter dem Mauszeiger.</param>
/// <param name="Timestamp">Lokale Uhrzeit des Klicks.</param>
public readonly record struct RawClick(
    MouseButtonKind Button,
    int X,
    int Y,
    uint Tick,
    IntPtr RootWindow,
    DateTime Timestamp);
