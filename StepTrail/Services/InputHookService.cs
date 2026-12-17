using System.ComponentModel;
using System.Runtime.InteropServices;
using StepTrail.Models;
using static StepTrail.Interop.NativeMethods;

namespace StepTrail.Services;

/// <summary>
/// Global low-level hooks for the mouse (WH_MOUSE_LL) and optionally the keyboard (WH_KEYBOARD_LL).
///
/// Both hooks run on a dedicated thread with its own message loop. That way the whole system's
/// input doesn't depend on the UI thread: even if WPF is busy, the callbacks return
/// immediately. The hooks are only installed between Start() and Stop().
/// </summary>
public sealed class InputHookService : IDisposable
{
    private const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_CAPITAL = 0x14;
    private const int VK_LWIN = 0x5B, VK_RWIN = 0x5C;
    private const uint VK_PACKET = 0xE7; // Unicode character inserted via SendInput (e.g. password managers)

    private readonly uint _ownProcessId = (uint)Environment.ProcessId;
    private readonly object _sync = new();

    // Keep the delegates in fields, otherwise the GC collects them while Windows still calls them.
    private LowLevelHookProc? _mouseProc;
    private LowLevelHookProc? _keyboardProc;
    private IntPtr _mouseHook;
    private IntPtr _keyboardHook;
    private Thread? _thread;
    private uint _threadId;

    // Used only by the hook thread -> no allocation per key press needed.
    private readonly byte[] _keyState = new byte[256];
    private readonly char[] _charBuffer = new char[8];

    private int _receivedClicks;
    private int _ignoredOwnClicks;

    /// <summary>Raised on the hook thread. Subscribers must return immediately.</summary>
    public event Action<RawClick>? Clicked;

    /// <summary>Raised on the hook thread (key presses only, no key-up events).</summary>
    public event Action<RawKey>? KeyPressed;

    /// <summary>Diagnostics: number of reported mouse button events since startup.</summary>
    public int ReceivedClicks => Volatile.Read(ref _receivedClicks);

    /// <summary>Diagnostics: of those, on own windows (ignored).</summary>
    public int IgnoredOwnClicks => Volatile.Read(ref _ignoredOwnClicks);

    public bool IsRunning
    {
        get { lock (_sync) return _thread is not null; }
    }

    /// <param name="includeKeyboard">Also install the keyboard hook.</param>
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

                // Force the thread's message queue before anyone sends PostThreadMessage.
                PeekMessage(out _, IntPtr.Zero, 0, 0, PM_NOREMOVE);

                IntPtr module = GetModuleHandle(null);
                _mouseProc = MouseCallback;
                _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, module, 0);
                if (_mouseHook == IntPtr.Zero)
                    startError = new Win32Exception(Marshal.GetLastWin32Error(), "The mouse hook could not be installed.");

                if (startError is null && includeKeyboard)
                {
                    _keyboardProc = KeyboardCallback;
                    _keyboardHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardProc, module, 0);
                    if (_keyboardHook == IntPtr.Zero)
                        startError = new Win32Exception(Marshal.GetLastWin32Error(), "The keyboard hook could not be installed.");
                }

                ready.Set();

                if (startError is null)
                {
                    // Low-level hooks are delivered during GetMessage.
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

                    // Ignore our own application and the recording overlay.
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
                    // Never let an exception escape from the hook.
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

                    // Don't record input into StepTrail itself.
                    if (pid != _ownProcessId)
                        KeyPressed?.Invoke(Translate(data, foreground, foregroundThread));
                }
                catch
                {
                    // Never let an exception escape from the hook.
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
            // Unicode character inserted via SendInput(KEYEVENTF_UNICODE): it's in the scan code.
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
            // Flag 4: do NOT change the target application's dead-key state (otherwise ^ and ´ stop working there).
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
