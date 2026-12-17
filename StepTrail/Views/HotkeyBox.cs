using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using StepTrail.Models;

namespace StepTrail.Views;

/// <summary>
/// Eingabefeld, das eine Tastenkombination aufnimmt: hineinklicken und die gewünschten Tasten drücken.
/// Tab (ohne Zusatztaste) wechselt wie gewohnt zum nächsten Feld, Esc bricht ab.
/// </summary>
public sealed class HotkeyBox : TextBox
{
    public static readonly DependencyProperty GestureProperty = DependencyProperty.Register(
        nameof(Gesture), typeof(HotkeyGesture), typeof(HotkeyBox),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((HotkeyBox)d).ShowGesture()));

    public HotkeyBox()
    {
        IsReadOnly = true;
        IsReadOnlyCaretVisible = false;
        IsUndoEnabled = false;
        Cursor = Cursors.Hand;
        ToolTip = "Hineinklicken und die neue Tastenkombination drücken";
        InputMethod.SetIsInputMethodEnabled(this, false);
    }

    public HotkeyGesture? Gesture
    {
        get => (HotkeyGesture?)GetValue(GestureProperty);
        set => SetValue(GestureProperty, value);
    }

    private void ShowGesture() => Text = Gesture?.DisplayText ?? string.Empty;

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        Text = "Tastenkombination drücken …";
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        ShowGesture();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = ToHotkeyModifiers(Keyboard.Modifiers);

        if (key == Key.Tab && modifiers is HotkeyModifiers.None or HotkeyModifiers.Shift)
            return; // normale Fokus-Navigation

        e.Handled = true;

        if (key == Key.Escape && modifiers == HotkeyModifiers.None)
        {
            ShowGesture();
            MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            return;
        }

        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt
            or Key.LWin or Key.RWin)
        {
            // Nur Zusatztasten gedrückt: Zwischenstand zeigen
            Text = KeyNamesPrefix(modifiers) + "…";
            return;
        }

        var gesture = new HotkeyGesture(modifiers, (uint)KeyInterop.VirtualKeyFromKey(key));
        if (!gesture.IsValid)
        {
            Text = $"{gesture.DisplayText} – bitte mit Strg, Alt oder Win kombinieren";
            return;
        }

        Gesture = gesture;
        ShowGesture();
    }

    private static string KeyNamesPrefix(HotkeyModifiers m) =>
        ((m & HotkeyModifiers.Ctrl) != 0 ? "Strg+" : "") +
        ((m & HotkeyModifiers.Shift) != 0 ? "Umschalt+" : "") +
        ((m & HotkeyModifiers.Alt) != 0 ? "Alt+" : "") +
        ((m & HotkeyModifiers.Win) != 0 ? "Win+" : "");

    private static HotkeyModifiers ToHotkeyModifiers(ModifierKeys keys)
    {
        var result = HotkeyModifiers.None;
        if (keys.HasFlag(ModifierKeys.Control)) result |= HotkeyModifiers.Ctrl;
        if (keys.HasFlag(ModifierKeys.Shift)) result |= HotkeyModifiers.Shift;
        if (keys.HasFlag(ModifierKeys.Alt)) result |= HotkeyModifiers.Alt;
        if (keys.HasFlag(ModifierKeys.Windows)) result |= HotkeyModifiers.Win;
        return result;
    }
}
