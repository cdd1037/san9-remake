using Godot;
using San9.Application.Authoring;

namespace San9.Client.Godot;

internal static class EditorNavigator
{
    public static void AddTools(Node header, Action<bool> show)
    {
        ContentEditorControls.ActionButton(header, "查找", () => show(false), "FindEntry").TooltipText = "跨页查找  Ctrl+P";
        ContentEditorControls.ActionButton(header, "更改", () => show(true), "ReviewChanges").TooltipText = "查看未保存的更改  Ctrl+Shift+P";
    }

    public static void Show(Control owner, IReadOnlyList<EditorEntry> entries, Action<EditorEntry> select,
        bool changes = false, string? title = null)
    {
        var dialog = new ConfirmationDialog { Title = title ?? (changes ? "未保存的更改" : "查找并跳转"),
            Name = "EditorNavigator", OkButtonText = "定位", CancelButtonText = "关闭", Exclusive = true };
        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 10);
        dialog.AddChild(column);
        var header = new HBoxContainer();
        column.AddChild(header);
        var search = new LineEdit { Name = "EditorQuery", PlaceholderText = "输入名称、类型或 ID，可用空格组合", ClearButtonEnabled = true,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        header.AddChild(search);
        var filter = new OptionButton { CustomMinimumSize = new(120, 0) };
        header.AddChild(filter);
        string[] pages = entries.Where(e => !changes || e.Change != DraftChange.None).Select(e => e.Page).Distinct().ToArray();
        filter.AddItem("全部类型");
        foreach (string page in pages) filter.AddItem(page);
        var results = new Tree { Name = "EditorResults", HideRoot = true, Columns = 5, ColumnTitlesVisible = true,
            SelectMode = Tree.SelectModeEnum.Row, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        column.AddChild(results);
        string[] titles = ["类型", "名称", "ID", changes ? "修改内容" : "说明", "状态"];
        for (int i = 0; i < titles.Length; i++)
        {
            results.SetColumnTitle(i, titles[i]);
            results.SetColumnTitleAlignment(i, HorizontalAlignment.Left);
        }
        foreach (var (index, width) in new[] { (0, 92), (2, 100), (4, 78) })
        {
            results.SetColumnExpand(index, false);
            results.SetColumnCustomMinimumWidth(index, width);
        }
        results.SetColumnExpandRatio(3, 2);
        var detail = new RichTextLabel { Name = "ResultDetail", AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new(0, changes ? 82 : 54), SelectionEnabled = true, ScrollActive = true };
        column.AddChild(detail);
        var count = new Label { Modulate = ContentEditorStyle.Muted };
        column.AddChild(count);
        EditorEntry? Selected() => results.GetSelected() is { } item ? entries[item.GetMetadata(0).AsInt32()] : null;
        void UpdateSelection()
        {
            var entry = Selected();
            dialog.GetOkButton().Disabled = entry is not { CanOpen: true };
            detail.Text = entry is null ? "" : changes && entry.Difference.Length > 0
                ? $"{entry.Name}　{entry.Difference}" : $"{entry.Name}　{entry.Detail}";
            detail.ScrollToLine(0);
            if (entry is not null)
                count.Text = $"{results.GetRoot().GetChildCount()} 项　" + (entry.CanOpen ? "↑ ↓ 选择，回车或双击定位" : "此条目仅供查阅");
        }
        void Apply()
        {
            if (dialog.IsQueuedForDeletion() || Selected() is not { CanOpen: true } entry) return;
            dialog.QueueFree();
            select(entry);
        }
        void Refresh()
        {
            string[] words = search.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            results.Clear();
            var root = results.CreateItem();
            int total = 0;
            TreeItem? first = null;
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if ((changes && entry.Change == DraftChange.None) || (filter.Selected > 0 && pages[filter.Selected - 1] != entry.Page) ||
                    !entry.Matches(words)) continue;
                var row = results.CreateItem(root);
                first ??= row;
                row.SetMetadata(0, i);
                row.SetText(0, entry.Page);
                row.SetText(1, entry.Name);
                row.SetText(2, entry.Number?.ToString() ?? "");
                string description = changes && entry.Difference.Length > 0 ? entry.Difference : entry.Detail;
                row.SetText(3, description.Length > 140 ? description[..139] + "…" : description);
                row.SetTooltipText(3, description.Length > 140 ? "选中后可在下方滚动查看全部内容" : description);
                row.SetText(4, entry.Change switch { DraftChange.Edited => "修改", DraftChange.Added => "新增", DraftChange.Removed => "删除", _ => entry.CanOpen ? "" : "只读" });
                row.SetCustomColor(4, entry.Change switch
                {
                    DraftChange.Added => new("91e4bd"), DraftChange.Removed => new("ffb4a8"), _ => ContentEditorStyle.Accent
                });
                total++;
            }
            first?.Select(0);
            if (first is not null) results.ScrollToItem(first);
            count.Text = total == 0 ? (changes && words.Length == 0 && filter.Selected == 0 ? "暂无未保存的更改" : "没有匹配的条目") :
                $"{total} 项　↑ ↓ 选择，回车或双击定位";
            UpdateSelection();
        }
        search.GuiInput += input =>
        {
            if (input is not InputEventKey { Pressed: true, Keycode: Key.Up or Key.Down } key) return;
            var row = results.GetSelected();
            var next = key.Keycode == Key.Down ? row?.GetNext() : row?.GetPrev();
            if (next is not null) { next.Select(0); results.ScrollToItem(next); }
            search.AcceptEvent();
        };
        search.TextChanged += _ => Refresh();
        search.TextSubmitted += _ => Apply();
        filter.ItemSelected += _ => Refresh();
        results.ItemSelected += UpdateSelection;
        results.ItemActivated += Apply;
        dialog.Confirmed += Apply;
        dialog.Canceled += dialog.QueueFree;
        ContentEditorControls.AttachDialog(owner, dialog);
        dialog.PopupCenteredClamped(new(880, 570), 0.9f);
        Refresh();
        search.GrabFocus();
    }
}
