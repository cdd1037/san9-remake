using Godot;
using San9.Application.Authoring;

namespace San9.Client.Godot;

/// <summary>Focused text editors keep their native keyboard undo. Toolbar actions always use the draft.</summary>
internal partial class EditorHistoryBar : HBoxContainer
{
    public Func<IEditorHistory?> History { get; init; } = null!;
    public Func<bool> Busy { get; init; } = null!;
    public Func<bool> Pending { get; init; } = null!;
    public Func<bool> HasChanges { get; init; } = null!;
    public Label Title { get; init; } = null!;
    public Action<bool> Move { get; init; } = null!;
    private Button _undo = null!, _redo = null!;
    private IEditorHistory? _lastHistory;
    private long _revision;
    private bool _pending;
    private double _delay;
    private string _caption = "";

    public override void _Ready()
    {
        _caption = Title.Text;
        _undo = ContentEditorControls.ActionButton(this, "撤销", () => Move(false), "UndoDraft");
        _redo = ContentEditorControls.ActionButton(this, "重做", () => Move(true), "RedoDraft");
        _undo.TooltipText = "撤销上一步修改  Ctrl+Z";
        _redo.TooltipText = "重做  Ctrl+Y / Ctrl+Shift+Z";
        _undo.Disabled = _redo.Disabled = true;
    }

    public override void _Process(double delta)
    {
        var history = Busy() ? null : History();
        bool pending = history is not null && Pending();
        _undo.Disabled = pending || history?.CanUndo != true;
        _redo.Disabled = pending || history?.CanRedo != true;
        if (history is null) return;
        if (_lastHistory != history || _revision != history.Revision || pending != _pending)
        {
            _lastHistory = history;
            _revision = history.Revision;
            _pending = pending;
            _delay = 0.15;
        }
        // Comparing a scenario can serialize a complete document. Check once after typing settles.
        if (_delay > 0 && (_delay -= delta) <= 0)
            Title.Text = pending || HasChanges() ? _caption + " *" : _caption;
    }

    public override void _Input(InputEvent input)
    {
        if (input is not (InputEventMouseButton or InputEventKey) || History() is not { } history) return;
        var focus = GetViewport().GuiGetFocusOwner();
        bool typing = input is InputEventKey { Pressed: true, CtrlPressed: false, AltPressed: false, MetaPressed: false } key &&
            (key.Unicode >= 32 || key.Keycode is Key.Backspace or Key.Delete);
        history.TypingTarget = typing && focus is LineEdit or TextEdit ? focus.GetInstanceId() : 0;
    }

    public bool HandleShortcut(InputEventKey key)
    {
        if (!key.CtrlPressed || key.AltPressed || key.Keycode is not (Key.Z or Key.Y)) return false;
        Move(key.Keycode == Key.Y || key.ShiftPressed);
        return true;
    }
}
