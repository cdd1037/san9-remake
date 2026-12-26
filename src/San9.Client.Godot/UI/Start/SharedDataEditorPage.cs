using Godot;
using San9.Application.Authoring;

namespace San9.Client.Godot;

/// <summary>Pages edit one parent-owned draft and expose pending control input to the global save.</summary>
public abstract partial class SharedDataEditorPage : Control
{
    public SharedDataEditorWorkspace Workspace { get; init; } = null!;
    public Action<string, bool> ReportStatus { get; init; } = null!;
    internal Action<EditorEntry> Navigate { get; set; } = _ => { };
    internal virtual void SelectObject(int id) { }
    internal virtual LineEdit? Search => null;
    internal Action ShowReferences { get; set; } = () => { };
    internal virtual int? SelectedId => null;
    private Button? _references;
    protected void AddTeachingTools(Node parent, int tacticId)
    {
        var count = new Label { Modulate = ContentEditorStyle.Muted, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        void Refresh() => count.Text = $"已学 {Workspace.Officers.Count(o => o.LearnedTactics.Contains(tacticId))} 人";
        ContentEditorControls.ActionButton(parent, "批量授予武将", () =>
        {
            if (!CanProcess()) return;
            EditorBatchDialog.Show(this, "批量设置共享武将的已学兵法", [Workspace.OfficerTacticBatchField(tacticId)], null, changed =>
            {
                Refresh();
                Status($"已修改 {changed} 名共享武将的兵法，尚未保存。");
            });
        }, "TeachTactic").TooltipText = "选择共享武将并预览学会或移除本兵法的效果。剧本单独设置的兵法保持不变。";
        parent.AddChild(count);
        Refresh();
    }

    internal DefinitionKind? Kind => this switch
    {
        OfficerEditorPage => DefinitionKind.Officer, FormationEditorPage => DefinitionKind.Formation,
        OfficeEditorPage => DefinitionKind.Office, RankEditorPage => DefinitionKind.Rank,
        TreasureEditorPage => DefinitionKind.Treasure, TacticEditorPage => DefinitionKind.Tactic,
        _ => null
    };
    internal int DisplayNumber(int id) => Kind is { } kind ? Workspace.Numbers.Get(kind, id) : id;
    protected string IdentityTooltip(int id) => Kind is { } kind ? Workspace.Numbers.Tooltip(kind, id) : $"ID {id}";

    protected void AddReferenceButton(Node heading)
    {
        _references = ContentEditorControls.ActionButton(heading, "查看关联", () => ShowReferences(), "ShowReferences");
        _references.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _references.TooltipText = "查找引用、被引用对象和剧本用途  Ctrl+R";
    }
    protected void RefreshReferenceButton()
    {
        if (_references is null) return;
        _references.Visible = SelectedId is not null;
        if (SelectedId is not int id) return;
        _references.Text = $"#{DisplayNumber(id)}  查看关联";
        _references.TooltipText = IdentityTooltip(id) + "\n查找引用、被引用对象和剧本用途  Ctrl+R";
    }
    public abstract bool HasPendingChanges { get; }
    public abstract bool CommitPending();
    public abstract void RefreshAfterSave();
    public virtual void Saved() { if (IsVisibleInTree()) RefreshAfterSave(); }
    public virtual void Activate() { }
    protected void Status(string message, bool error = false) => ReportStatus(message, error);

    protected bool ApplyMilitaryEdit(Func<MilitaryEditConfirmation?> edit, Action applied, Action? rejected = null, string errorPrefix = "")
    {
        MilitaryEditConfirmation? confirmation;
        try { confirmation = edit(); }
        catch (InvalidDataException error)
        {
            rejected?.Invoke();
            Status(errorPrefix + error.Message, true);
            return false;
        }
        if (confirmation is null)
        {
            applied();
            return true;
        }
        rejected?.Invoke();
        var dialog = new ConfirmationDialog
        {
            Title = "修改优化伴侣水军预设",
            DialogText = confirmation.Message + "\n要同时移除这些预设并应用修改吗？",
            OkButtonText = "移除预设并应用", CancelButtonText = "保留现有设置", Exclusive = true
        };
        dialog.Confirmed += () =>
        {
            dialog.QueueFree();
            if (!CanProcess()) return;
            try { confirmation.Apply(); }
            catch (InvalidDataException error) { Status(errorPrefix + error.Message, true); return; }
            applied();
            Status("已移除冲突的优化伴侣水军预设，修改尚未保存。");
        };
        dialog.Canceled += () => dialog.QueueFree();
        AddChild(dialog);
        dialog.PopupCentered(new(640, 200));
        return false;
    }
}
