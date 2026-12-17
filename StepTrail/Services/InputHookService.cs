using System.ComponentModel;
using System.Runtime.InteropServices;
using StepTrail.Models;
using static StepTrail.Interop.NativeMethods;

namespace StepTrail.Services;

/// <summary>
/// Globale Low-Level-Hooks für Maus (WH_MOUSE_LL) und optional Tastatur (WH_KEYBOARD_LL).
///
/// Beide Hooks laufen auf einem eigenen Thread mit eigener Message-Loop. Damit hängt die
/// Eingabe des ganzen Systems nicht am UI-Thread: Selbst wenn WPF gerade beschäftigt ist,
/// kehren die Callbacks sofort zurück. Installiert sind die Hooks nur zwischen Start() und Stop().
/// </summary>
public sealed class InputHookService : IDisposable
{
    private const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_CAPITAL = 0x14;
    private const int VK_LWIN = 0x5B, VK_RWIN = 0x5C;
    private const uint VK_PACKET = 0xE7; // per SendInput eingefügtes Unicode-Zeichen (z. B. Passwortmanager)

    private readonly uint _ownProcessId = (uint)Environment.ProcessId;
    private readonly object _sync = new();

    // Delegates als Felder halten, sonst sammelt der GC sie ein, während Windows sie noch aufruft.
    private LowLevelHookProc? _mouseProc;
    private LowLevelHookProc? _keyboardProc;
    private IntPtr _mouseHook;
    private IntPtr _keyboardHook;
    private Thread? _thread;
    private uint _threadId;

    // Nur vom Hook-Thread benutzt -> keine Allokation pro Tastendruck nötig.
    private readonly byte[] _keyState = new byte[256];
    private readonly char[] _charBuffer = new char[8];

    private int _receivedClicks;
    private int _ignoredOwnClicks;

    /// <summary>Wird auf dem Hook-Thread ausgelöst. Abonnenten müssen sofort zurückkehren.</summary>
    public event Action<RawClick>? Clicked;

    /// <summary>Wird auf dem Hook-Thread ausgelöst (nur Tastendrücke, keine Loslass-Ereignisse).</summary>
    public event Action<RawKey>? KeyPressed;

    /// <summary>Diagnose: Anzahl gemeldeter Maustasten-Ereignisse seit Programmstart.</summary>
    public int ReceivedClicks => Volatile.Read(ref _receivedClicks);

    /// <summary>Diagnose: davon auf eigene Fenster (ignoriert).</summary>
    public int IgnoredOwnClicks => Volatile.Read(ref _ignoredOwnClicks);

    public bool IsRunning
    {
        get { lock (_sync) return _thread is not null; }
    }

    /// <param name="includeKeyboard">Tastatur-Hook zusätzlich installieren.</param>
    public void Start(bool includeKeyboard)
    {
        lock (_sync)
        {
            if (_thread is not null) return;

            Exception? startError = null;
            using var ready = new ManualResetEventSlim(false);

            var thread = new Thread(() =>
            {
                _threadId = GetCurrentThreadId();

                // Message-Queue des Threads erzwingen, bevor jemand PostThreadMessage schickt.
                PeekMessage(out _, IntPtr.Zero, 0, 0, PM_NOREMOVE);

                IntPtr module = GetModuleHandle(null);
                _mouseProc = MouseCallback;
                _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, module, 0);
                if (_mouseHook == IntPtr.Zero)
                    startError = new Win32Exception(Marshal.GetLastWin32Error(), "Maus-Hook konnte nicht installiert werden.");

                if (startError is null && includeKeyboard)
                {
                    _keyboardProc = KeyboardCallback;
                    _keyboardHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardProc, module, 0);
                    if (_keyboardHook == IntPtr.Zero)
                        startError = new Win32Exception(Marshal.GetLastWin32Error(), "Tastatur-Hook konnte nicht installiert werden.");
                }

                ready.Set();

                if (startError is null)
                {
                    // Low-Level-Hooks werden während GetMessage zugestellt.
                    while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0)
                    {
                    }
                }

                if (_keyboardHook != IntPtr.Zero) UnhookWindowsHookEx(_keyboardHook);
                if (_mouseHook != IntPtr.Zero) UnhookWindowsHookEx(_mouseHook);
                _keyboardHook = IntPtr.Zero;
                _mouseHook = IntPtr.Zero;
            })
            {
                IsBackground = true,
                Name = "StepTrail.InputHook",
                Priority = ThreadPriority.AboveNormal,
            };

            thread.Start();
            ready.Wait();

            if (startError is not null)
            {
                thread.Join(TimeSpan.FromSeconds(1));
                throw startError;
            }
            _thread = thread;
        }
    }

    public void Stop()
    {
        Thread? thread;
        lock (_sync)
        {
            thread = _thread;
            if (thread is null) return;
            _thread = null;
        }

        PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        thread.Join(TimeSpan.FromSeconds(2));
    }

    private IntPtr MouseCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int message = unchecked((int)wParam.ToInt64());
            if (message is WM_LBUTTONDOWN or WM_RBUTTONDOWN)
            {
                try
                {
                    Interlocked.Increment(ref _receivedClicks);
                    var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    IntPtr root = GetAncestor(WindowFromPoint(data.pt), GA_ROOT);
                    GetWindowThreadProcessId(root, out uint pid);

                    // Eigene Anwendung und Aufnahme-Overlay ignorieren.
                    if (pid != _ownProcessId)
                    {
                        var button = message == WM_LBUTTONDOWN ? MouseButtonKind.Left : MouseButtonKind.Right;
                        Clicked?.Invoke(new RawClick(button, data.pt.X, data.pt.Y, data.time, root, DateTime.Now));
                    }
                    else
                    {
                        Interlocked.Increment(ref _ignoredOwnClicks);
                    }
                }
                catch
                {
                    // Im Hook niemals eine Exception nach außen lassen.
                }
            }
        }

        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private IntPtr KeyboardCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int message = unchecked((int)wParam.ToInt64());
            if (message is WM_KEYDOWN or WM_SYSKEYDOWN)
            {
                try
                {
                    var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                    IntPtr foreground = GetForegroundWindow();
                    uint foregroundThread = GetWindowThreadProcessId(foreground, out uint pid);

                    // Eingaben in StepTrail selbst nicht aufzeichnen.
                    if (pid != _ownProcessId)
                        KeyPressed?.Invoke(Translate(data, foreground, foregroundThread));
                }
                catch
                {
                    // Im Hook niemals eine Exception nach außen lassen.
                }
            }
        }

        return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    private RawKey Translate(in KBDLLHOOKSTRUCT data, IntPtr foreground, uint foregroundThread)
    {
        var modifiers = KeyModifiers.None;
        if (IsDown(VK_SHIFT)) modifiers |= KeyModifiers.Shift;
        if (IsDown(VK_CONTROL)) modifiers |= KeyModifiers.Ctrl;
        if (IsDown(VK_MENU) || (data.flags & LLKHF_ALTDOWN) != 0) modifiers |= KeyModifiers.Alt;
        if (IsDown(VK_LWIN) || IsDown(VK_RWIN)) modifiers |= KeyModifiers.Win;

        string? text = null;
        bool isDead = false;

        if (data.vkCode == VK_PACKET)
        {
            // Unicode-Zeichen, das per SendInput(KEYEVENTF_UNICODE) eingefügt wurde: steckt im Scancode.
            text = ((char)data.scanCode).ToString();
        }
        else if (!KeyNames.IsModifierKey(data.vkCode))
        {
            Array.Clear(_keyState);
            if ((modifiers & KeyModifiers.Shift) != 0) _keyState[VK_SHIFT] = 0x80;
            if ((modifiers & KeyModifiers.Ctrl) != 0) _keyState[VK_CONTROL] = 0x80;
            if ((modifiers & KeyModifiers.Alt) != 0) _keyState[VK_MENU] = 0x80;
            if ((GetKeyState(VK_CAPITAL) & 0x0001) != 0) _keyState[VK_CAPITAL] = 0x01;

            IntPtr layout = GetKeyboardLayout(foregroundThread);
            // Flag 4: Tottasten-Zustand der Zielanwendung NICHT verändern (sonst funktionieren ^ und ´ dort nicht mehr).
            int count = ToUnicodeEx(data.vkCode, data.scanCode, _keyState, _charBuffer, _charBuffer.Length,
                TOUNICODE_NO_STATE_CHANGE, layout);
            if (count > 0)
            {
                text = new string(_charBuffer, 0, count);
            }
            else if (count < 0)
            {
                isDead = true;
                text = _charBuffer[0].ToString();
            }
        }

        return new RawKey(data.vkCode, data.scanCode, (data.flags & LLKHF_EXTENDED) != 0, text, isDead,
            modifiers, foreground, DateTime.Now);
    }

    private static bool IsDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    public void Dispose() => Stop();
}
