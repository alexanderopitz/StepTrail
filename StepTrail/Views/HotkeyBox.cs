using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using StepTrail.Models;

namespace StepTrail.Views;

/// <summary>
/// Input field that records a key combination: click into it and press the keys you want.
/// Tab (without a modifier) moves to the next field as usual, Esc cancels.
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
        ToolTip = "Click here and press the new key combination";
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
        Text = "Press a key combination …";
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
            return; // normal focus navigation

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
            // Only modifiers pressed: show the intermediate state
            Text = KeyNamesPrefix(modifiers) + "…";
            return;
        }

        var gesture = new HotkeyGesture(modifiers, (uint)KeyInterop.VirtualKeyFromKey(key));
        if (!gesture.IsValid)
        {
            Text = $"{gesture.DisplayText} – combine it with Ctrl, Alt or Win";
            return;
        }

        Gesture = gesture;
        ShowGesture();
    }

    private static string KeyNamesPrefix(HotkeyModifiers m) =>
        ((m & HotkeyModifiers.Ctrl) != 0 ? "Ctrl+" : "") +
        ((m & HotkeyModifiers.Shift) != 0 ? "Shift+" : "") +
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
