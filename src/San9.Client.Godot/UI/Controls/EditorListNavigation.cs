using Godot;

namespace San9.Client.Godot;

/// <summary>Route unmodified navigation keys before native list type-ahead, without stealing focus.</summary>
internal partial class EditorListNavigation : Node
{
    private Func<bool>? _enabled;

    public static void Bind(Control list, Func<bool>? enabled = null) =>
        list.AddChild(new EditorListNavigation { _enabled = enabled });

    public static void Bind(Control list, LineEdit search)
    {
        Bind(list);
        search.GuiInput += input =>
        {
            if (input is not InputEventKey { Pressed: true, Keycode: Key.Up or Key.Down } key ||
                list is ItemList { ItemCount: 0 }) return;
            Move(list, key.Keycode);
            search.AcceptEvent();
        };
    }

    public override void _Input(InputEvent input)
    {
        if (input is not InputEventKey { Pressed: true, Keycode: Key.W or Key.S or Key.A or Key.D } key ||
            key.GetModifiersMask() != 0) return;
        var list = GetParent<Control>();
        if (!list.IsVisibleInTree() || _enabled?.Invoke() == false) return;
        var viewport = GetViewport();
        var focus = viewport.GuiGetFocusOwner();
        if (focus is LineEdit or TextEdit || (focus is ItemList or Tree && focus != list) ||
            viewport.GuiIsDragging() || Input.IsMouseButtonPressed(MouseButton.Left)) return;

        viewport.SetInputAsHandled();
        Move(list, key.Keycode);
    }

    private static void Move(Control list, Key key)
    {
        int direction = key is Key.W or Key.A or Key.Up ? -1 : 1;
        bool page = key is Key.A or Key.D;
        if (list is ItemList items) Move(items, direction, page);
        else if (list is Tree tree) Move(tree, direction, page);
    }

    private static void Move(ItemList list, int direction, bool page)
    {
        if (list.ItemCount == 0) return;
        int current = list.GetSelectedItems().FirstOrDefault(-1);
        int step = page && list.ItemCount > 1
            ? PageRows(list.Size.Y, list.GetItemRect(1).Position.Y - list.GetItemRect(0).Position.Y) : 1;
        int row = current < 0 ? 0 : Math.Clamp(current + direction * step, 0, list.ItemCount - 1);
        if (row == current) return;
        list.Select(row);
        list.EnsureCurrentIsVisible();
        // Unlike TreeItem.Select, ItemList.Select does not notify the form.
        list.EmitSignal(ItemList.SignalName.ItemSelected, row);
    }

    private static void Move(Tree tree, int direction, bool page)
    {
        if (tree.GetRoot() is not { } root) return;
        var current = tree.GetSelected();
        var target = current;
        int steps = page && current is not null
            ? PageRows(tree.Size.Y, tree.GetItemAreaRect(current).Size.Y, tree.ColumnTitlesVisible) : 1;
        if (current is null) direction = 1;
        for (var row = current ?? root; steps > 0;)
        {
            row = direction > 0 ? row.GetNextVisible() : row.GetPrevVisible();
            if (row is null || row == root) break;
            if (!row.IsVisibleInTree() || !row.IsSelectable(0)) continue;
            target = row;
            steps--;
        }
        if (target is null || target == current) return;
        target.Select(0);
        tree.ScrollToItem(target);
    }

    private static int PageRows(float height, float rowHeight, bool header = false) =>
        rowHeight > 0 ? Math.Max(1, (int)(height / rowHeight) - (header ? 1 : 0)) : 1;
}
