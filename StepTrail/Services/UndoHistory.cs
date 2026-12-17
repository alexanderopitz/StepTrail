namespace StepTrail.Services;

/// <summary>
/// Rückgängig/Wiederholen über Schnappschüsse des Projekts (kompaktes JSON).
/// Die Bilder selbst ändern sich beim Bearbeiten nie (alles sind Daten), daher sind die
/// Schnappschüsse klein und das Verfahren robust: jede Änderung ist automatisch rückgängig machbar.
/// </summary>
public sealed class UndoHistory
{
    private const int MaxEntries = 100;

    private readonly LinkedList<string> _undo = new();
    private readonly Stack<string> _redo = new();
    private string? _lastMergeKey;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>
    /// Merkt sich den Zustand vor einer Änderung. Folgeänderungen mit demselben <paramref name="mergeKey"/>
    /// (z. B. Tippen im selben Textfeld, Ziehen am selben Regler) werden zu einem Schritt zusammengefasst.
    /// </summary>
    public void Record(string stateBefore, string? mergeKey)
    {
        _redo.Clear();
        if (mergeKey is not null && mergeKey == _lastMergeKey) return;

        _undo.AddLast(stateBefore);
        if (_undo.Count > MaxEntries) _undo.RemoveFirst();
        _lastMergeKey = mergeKey;
    }

    public string? Undo(string currentState)
    {
        if (_undo.Last is not { } last) return null;
        _undo.RemoveLast();
        _redo.Push(currentState);
        _lastMergeKey = null;
        return last.Value;
    }

    public string? Redo(string currentState)
    {
        if (_redo.Count == 0) return null;
        _undo.AddLast(currentState);
        _lastMergeKey = null;
        return _redo.Pop();
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        _lastMergeKey = null;
    }
}
