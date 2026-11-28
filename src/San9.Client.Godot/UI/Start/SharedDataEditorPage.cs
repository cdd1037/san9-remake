using Godot;
using San9.Application.Authoring;

namespace San9.Client.Godot;

/// <summary>Pages edit one parent-owned draft and expose pending control input to the global save.</summary>
public abstract partial class SharedDataEditorPage : Control
{
    public SharedDataEditorWorkspace Workspace { get; init; } = null!;
    public Action<string, bool> ReportStatus { get; init; } = null!;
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
