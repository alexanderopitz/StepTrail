using StepTrail.Models;

namespace StepTrail.ViewModels;

/// <summary>
/// Zugriff auf das geöffnete Projekt für Teil-ViewModels. Jede Änderung am Modell läuft über
/// <see cref="Change"/> bzw. <see cref="BeginChange"/>/<see cref="EndChange"/>, damit sie
/// rückgängig gemacht werden kann.
/// </summary>
public interface IEditorHost
{
    string? ProjectFolder { get; }
    AppSettings Settings { get; }

    StepData? FindStep(Guid id);

    /// <summary>Beginnt eine länger dauernde Änderung (z. B. Ziehen mit der Maus). Verschachtelbar.</summary>
    void BeginChange();

    /// <summary>Schließt die Änderung ab; gleiche <paramref name="mergeKey"/>s werden zusammengefasst.</summary>
    void EndChange(string? mergeKey = null);

    void Change(Action mutate, string? mergeKey = null);
}
