namespace StepTrail.Models;

/// <summary>
/// A click as delivered by the low-level hook. Deliberately a small value type
/// so the hook callback only has to copy it and return immediately.
/// </summary>
/// <param name="Button">Left or right mouse button.</param>
/// <param name="X">Screen X in physical pixels (virtual desktop).</param>
/// <param name="Y">Screen Y in physical pixels (virtual desktop).</param>
/// <param name="Tick">System timestamp in ms (MSLLHOOKSTRUCT.time), for double-click detection.</param>
/// <param name="RootWindow">Top-level window under the mouse pointer.</param>
/// <param name="Timestamp">Local time of the click.</param>
public readonly record struct RawClick(
    MouseButtonKind Button,
    int X,
    int Y,
    uint Tick,
    IntPtr RootWindow,
    DateTime Timestamp);
