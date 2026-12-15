namespace San9.Application.Authoring;

/// <summary>One history per draft. A nonzero typing target groups adjacent keystrokes in the same field.</summary>
public interface IEditorHistory
{
    bool CanUndo { get; }
    bool CanRedo { get; }
    long Revision { get; }
    ulong TypingTarget { set; }
    bool Undo();
    bool Redo();
}

internal sealed class EditorHistory<T>(Func<T> capture, Action<T> restore) : IEditorHistory
{
    private const int Limit = 100;
    private readonly List<T> _undo = [], _redo = [];
    private long _lastInput;
    private ulong _previousTarget;
    private bool _grouping;
    public ulong TypingTarget { private get; set; }
    public bool CanUndo => _undo.Count != 0;
    public bool CanRedo => _redo.Count != 0;
    public long Revision { get; private set; }

    public void Record()
    {
        if (_grouping) return;
        long now = Environment.TickCount64;
        if (TypingTarget == 0 || TypingTarget != _previousTarget || now - _lastInput > 900)
        {
            if (_undo.Count == Limit) _undo.RemoveAt(0);
            _undo.Add(capture());
        }
        _previousTarget = TypingTarget;
        _lastInput = now;
        _redo.Clear();
        Revision++;
    }

    public void Group(Action edit)
    {
        if (_grouping) { edit(); return; }
        var initial = capture();
        _grouping = true;
        try { edit(); }
        catch { restore(initial); throw; }
        finally { _grouping = false; }
        if (_undo.Count == Limit) _undo.RemoveAt(0);
        _undo.Add(initial);
        _previousTarget = 0;
        _redo.Clear();
        Revision++;
    }

    public bool Undo() => Move(_undo, _redo);
    public bool Redo() => Move(_redo, _undo);

    private bool Move(List<T> from, List<T> to)
    {
        if (from.Count == 0) return false;
        to.Add(capture());
        restore(from[^1]);
        from.RemoveAt(from.Count - 1);
        _previousTarget = 0;
        Revision++;
        return true;
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        _previousTarget = 0;
        Revision++;
    }
}
