namespace StepTrail.ViewModels;

/// <summary>Trennt Dialoge (View) vom ViewModel, damit das ViewModel testbar bleibt.</summary>
public interface IDialogService
{
    /// <summary>Lässt den Benutzer eine .stepguide-Datei oder project.json auswählen; null bei Abbruch.</summary>
    string? PickProjectFile(string initialFolder);

    /// <summary>Speichern-Dialog; null bei Abbruch.</summary>
    string? PickSaveFile(string title, string filter, string defaultFileName, string? initialFolder);

    /// <summary>Ordnerauswahl; null bei Abbruch.</summary>
    string? PickFolder(string title, string? initialFolder);

    /// <summary>Ungespeicherte Änderungen: speichern, verwerfen oder abbrechen?</summary>
    SaveChoice AskSaveChanges(string title);

    /// <summary>Ja/Nein-Frage.</summary>
    bool Confirm(string message);

    void ShowError(string message);
}
