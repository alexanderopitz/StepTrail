using System.Windows;

namespace StepTrail.Views;

/// <summary>Settings. DataContext = MainViewModel; changes are saved immediately.</summary>
public partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
