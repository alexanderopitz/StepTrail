using StepTrail.Models;

namespace StepTrail.ViewModels;

/// <summary>
/// Access to the open project for child view models. Every change to the model goes through
/// <see cref="Change"/> or <see cref="BeginChange"/>/<see cref="EndChange"/> so it
/// can be undone.
/// </summary>
public interface IEditorHost
{
    string? ProjectFolder { get; }
    AppSettings Settings { get; }

    StepData? FindStep(Guid id);

    /// <summary>Begins a longer change (e.g. dragging with the mouse). Can be nested.</summary>
    void BeginChange();

    /// <summary>Completes the change; equal <paramref name="mergeKey"/>s are combined.</summary>
    void EndChange(string? mergeKey = null);

    void Change(Action mutate, string? mergeKey = null);
}
