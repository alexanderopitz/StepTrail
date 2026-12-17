using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Win32;
using StepTrail.Models;

namespace StepTrail.Services;

/// <summary>
/// Switches between the light and dark Slate theme: WPF's Fluent styles for the standard controls
/// (<see cref="Application.ThemeMode"/>) plus our own brushes (Themes/Light.xaml, Themes/Dark.xaml).
/// With <see cref="AppTheme.System"/> it follows the Windows setting "Choose your app mode", also while running.
/// </summary>
public static class ThemeService
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private static AppTheme _preference = AppTheme.System;
    private static bool _listening;

    /// <summary>The theme currently shown (after resolving "System").</summary>
    public static bool IsDark { get; private set; }

    /// <summary>Applies the preference. Call on the UI thread.</summary>
    public static void Apply(AppTheme preference)
    {
        _preference = preference;
        if (!_listening)
        {
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            _listening = true;
        }
        Update();
    }

    public static void Stop()
    {
        if (!_listening) return;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _listening = false;
    }

    /// <summary>true if Windows is set to dark mode for apps.</summary>
    public static bool WindowsUsesDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        // Switching the app mode in Windows raises the "General" category.
        if (_preference == AppTheme.System && e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color)
            Application.Current?.Dispatcher.BeginInvoke(Update);
    }

    private static void Update()
    {
        var app = Application.Current;
        if (app is null) return;

        bool dark = _preference switch
        {
            AppTheme.Dark => true,
            AppTheme.Light => false,
            _ => WindowsUsesDarkMode(),
        };
        if (dark == IsDark && _initialized) return;
        _initialized = true;
        IsDark = dark;

        app.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;

        var dictionaries = app.Resources.MergedDictionaries;
        foreach (var old in dictionaries.Where(IsOwnColors).ToList()) dictionaries.Remove(old);
        // Added last so our keys win over anything with the same name.
        dictionaries.Add(new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/StepTrail;component/Themes/{(dark ? "Dark" : "Light")}.xaml"),
        });

        UpdateButtonStyle(app);

        if (!_titleBarHooked)
        {
            // Every window that opens later gets the matching title bar as well.
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                new RoutedEventHandler((s, _) => ApplyTitleBar((Window)s)));
            _titleBarHooked = true;
        }
        foreach (Window window in app.Windows) ApplyTitleBar(window);
    }

    private static bool _titleBarHooked;

    /// <summary>
    /// Implicit style for standard buttons: the Fluent style of the current mode plus toolbar spacing.
    /// It is built here because XAML's BasedOn is resolved only once and would keep the old mode.
    /// </summary>
    private static void UpdateButtonStyle(Application app)
    {
        Style? fluent = null;
        foreach (var dictionary in app.Resources.MergedDictionaries)
        {
            if (dictionary.Source?.OriginalString.Contains("PresentationFramework.Fluent", StringComparison.OrdinalIgnoreCase) == true &&
                dictionary[typeof(Button)] is Style style)
            {
                fluent = style;
            }
        }

        var buttonStyle = new Style(typeof(Button), fluent);
        buttonStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12, 6, 12, 6)));
        buttonStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 0, 6, 0)));
        buttonStyle.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 32.0));
        buttonStyle.Seal();
        app.Resources[typeof(Button)] = buttonStyle;
    }

    // ---- Dark title bar (Windows 10 20H1+ / Windows 11) ----

    private const int DwmUseImmersiveDarkMode = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private static void ApplyTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        int value = IsDark ? 1 : 0;
        _ = DwmSetWindowAttribute(handle, DwmUseImmersiveDarkMode, ref value, sizeof(int));
    }

    private static bool _initialized;

    // Only our own palettes – WPF's Fluent dictionaries also live under ".../Themes/" and must stay.
    private static bool IsOwnColors(ResourceDictionary dictionary) =>
        dictionary.Source?.OriginalString is { } source &&
        (source.EndsWith("Themes/Light.xaml", StringComparison.OrdinalIgnoreCase) ||
         source.EndsWith("Themes/Dark.xaml", StringComparison.OrdinalIgnoreCase)) &&
        !source.Contains("PresentationFramework", StringComparison.OrdinalIgnoreCase);
}
