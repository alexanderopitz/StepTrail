using System.Windows;
using System.Windows.Interop;
using StepTrail.Models;
using static StepTrail.Interop.NativeMethods;

namespace StepTrail.Services;

/// <summary>
/// Globale Hotkeys über RegisterHotKey. Die Nachrichten (WM_HOTKEY) kommen
/// am Fenster an, an das der Dienst angehängt wurde (das Hauptfenster).
/// </summary>
public sealed class HotkeyService : IDisposable
{
    private readonly Dictionary<int, Action> _actions = [];
    private HwndSource? _source;

    public void Attach(Window window)
    {
        var handle = new WindowInteropHelper(window).EnsureHandle();
        _source = HwndSource.FromHwnd(handle);
        _source.AddHook(WndProc);
    }

    /// <summary>Registriert einen Hotkey. false, wenn die Kombination schon von einer anderen App belegt ist.</summary>
    public bool Register(int id, HotkeyGesture gesture, Action action)
    {
        if (_source is null) throw new InvalidOperationException("Zuerst Attach() aufrufen.");

        Unregister(id);
        if (!gesture.IsValid) return false;
        if (!RegisterHotKey(_source.Handle, id, (uint)gesture.Modifiers | MOD_NOREPEAT, gesture.VirtualKey))
            return false;

        _actions[id] = action;
        return true;
    }

    public void Unregister(int id)
    {
        if (_source is null) return;
        UnregisterHotKey(_source.Handle, id);
        _actions.Remove(id);
    }

    /// <summary>Alle Hotkeys freigeben (z. B. während im Einstellungsdialog ein neues Kürzel eingegeben wird).</summary>
    public void UnregisterAll()
    {
        foreach (int id in _actions.Keys.ToList()) Unregister(id);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && _actions.TryGetValue(wParam.ToInt32(), out var action))
        {
            action();
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_source is null) return;
        UnregisterAll();
        _source.RemoveHook(WndProc);
        _source = null;
    }
}
