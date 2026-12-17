namespace StepTrail.Services;

/// <summary>
/// Undo/redo via snapshots of the project (compact JSON).
/// The images themselves never change while editing (everything is data), so the
/// snapshots are small and the approach is robust: every change can be undone automatically.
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
    /// Remembers the state before a change. Follow-up changes with the same <paramref name="mergeKey"/>
    /// (e.g. typing in the same text box, dragging the same slider) are combined into one step.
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
