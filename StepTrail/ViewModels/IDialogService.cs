namespace StepTrail.ViewModels;

/// <summary>Separates dialogs (view) from the view model so the view model stays testable.</summary>
public interface IDialogService
{
    /// <summary>Lets the user pick a .stepguide file or project.json; null if canceled.</summary>
    string? PickProjectFile(string initialFolder);

    /// <summary>Save dialog; null if canceled.</summary>
    string? PickSaveFile(string title, string filter, string defaultFileName, string? initialFolder);

    /// <summary>Folder picker; null if canceled.</summary>
    string? PickFolder(string title, string? initialFolder);

    /// <summary>Unsaved changes: save, discard or cancel?</summary>
    SaveChoice AskSaveChanges(string title);

    /// <summary>Yes/no question.</summary>
    bool Confirm(string message);

    void ShowError(string message);
}
