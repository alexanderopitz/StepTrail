using System.Windows;

namespace StepTrail.Views;

/// <summary>Aufnahme-Einstellungen. DataContext = MainViewModel; Änderungen werden sofort gespeichert.</summary>
public partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
