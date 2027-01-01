using Godot;
using San9.Application.Authoring;

namespace San9.Client.Godot;

/// <summary>Keep the selection independent of the filter, and show exactly what will be applied.</summary>
internal static class EditorBatchDialog
{
    public static void Show(Control owner, string title, IReadOnlyList<BatchField> fields, int? current, Action<int> applied)
    {
        var dialog = new ConfirmationDialog { Name = "BatchEdit", Title = title, Exclusive = true, DialogHideOnOk = false,
            OkButtonText = "应用到草稿", CancelButtonText = "取消" };
        var layout = new VBoxContainer();
        layout.AddThemeConstantOverride("separation", 10);
        dialog.AddChild(layout);
        HBoxContainer Line()
        {
            var box = new HBoxContainer();
            box.AddThemeConstantOverride("separation", 8);
            layout.AddChild(box);
            return box;
        }
        var config = Line();
        bool tacticsOnly = fields.All(f => f.IsToggle);
        var group = new OptionButton { Name = "BatchGroup", Visible = !tacticsOnly && fields.Any(f => f.IsToggle) };
        group.AddItem("数值");
        group.AddItem("已学兵法");
        if (tacticsOnly) group.Select(1);
        config.AddChild(group);
        var field = new OptionButton { Name = "BatchField", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, FitToLongestItem = false };
        field.Visible = fields.Count > 1;
        if (fields.Count == 1) config.AddChild(new Label { Text = fields[0].Name, TooltipText = fields[0].Name,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        var operation = new OptionButton { Name = "BatchOperation", CustomMinimumSize = new(142, 0) };
        var value = new LineEdit { Name = "BatchValue", Text = "0", CustomMinimumSize = new(136, 0),
            PlaceholderText = "整数", SelectAllOnFocus = true };
        config.AddChild(field);
        config.AddChild(operation);
        config.AddChild(value);
        var filters = Line();
        var search = new LineEdit { Name = "BatchQuery", PlaceholderText = "名称、ID 或所属，空格组合", ClearButtonEnabled = true,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        filters.AddChild(search);
        var scope = new OptionButton { Name = "BatchScope" };
        foreach (string text in new[] { "全部", "已选", "有变化", "超出范围" }) scope.AddItem(text);
        filters.AddChild(scope);
        var results = new Tree { Name = "BatchResults", HideRoot = true, Columns = 6, ColumnTitlesVisible = true,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill, SelectMode = Tree.SelectModeEnum.Row };
        var root = results.CreateItem();
        var items = new Dictionary<int, TreeItem>();
        var selected = new HashSet<int>();
        var visible = new List<int>();
        var summary = new Label { Name = "BatchSummary", ClipText = true, MaxLinesVisible = 1,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, MouseFilter = Control.MouseFilterEnum.Pass };
        BatchPreview? preview = null;
        BatchField Field() => fields[field.GetSelectedId()];
        int changed = 0;
        var table = ContentEditorControls.ActionButton(config, "表格编辑", () =>
        {
            try
            {
                ShowTable(dialog, Field().Table(selected), selected.Count, count =>
                {
                    dialog.QueueFree();
                    applied(count);
                });
            }
            catch (InvalidDataException error) { Message(error.Message, true); }
        }, "BatchTable");
        table.TooltipText = "按 ID 编辑已选对象的多列数值，支持复制到表格软件再粘回。使用当前草稿值，忽略尚未应用的批量预览。";
        void SelectVisible(bool enabled)
        {
            if (enabled) selected.UnionWith(visible); else selected.ExceptWith(visible);
            Filter();
        }
        ContentEditorControls.ActionButton(filters, "全选当前", () => SelectVisible(true), "BatchSelectResults").TooltipText = "选中筛选结果，保留隐藏的选择";
        ContentEditorControls.ActionButton(filters, "取消当前", () => SelectVisible(false), "BatchDeselectResults").TooltipText = "取消选中筛选结果，保留隐藏的选择";
        ContentEditorControls.ActionButton(filters, "清空", () => { selected.Clear(); Filter(); }, "BatchClear");
        layout.AddChild(results);
        EditorListNavigation.Bind(results);
        string[] titles = ["选择", "名称", "范围", "原值", "新值", "说明"];
        for (int i = 0; i < titles.Length; i++)
        {
            results.SetColumnTitle(i, titles[i]);
            results.SetColumnTitleAlignment(i, i == 0 ? HorizontalAlignment.Center : HorizontalAlignment.Left);
        }
        foreach (var (index, width) in new[] { (0, 58), (3, 104), (4, 104) })
        {
            results.SetColumnExpand(index, false);
            results.SetColumnCustomMinimumWidth(index, width);
        }
        results.SetColumnExpandRatio(2, 2);
        layout.AddChild(summary);
        void Message(string text, bool error = false)
        {
            summary.Text = summary.TooltipText = text;
            summary.Modulate = error ? new("ffb4a8") : ContentEditorStyle.Muted;
            dialog.GetOkButton().Disabled = error || changed == 0;
            dialog.OkButtonText = changed == 0 || error ? "应用到草稿" : $"应用 {changed} 项";
        }
        void Filter()
        {
            table.Disabled = selected.Count == 0;
            if (preview is null) return;
            string[] words = ContentEditorControls.SearchTerms(search.Text);
            int invalid = 0, hidden = 0;
            changed = 0;
            visible.Clear();
            foreach (var row in preview.Rows)
            {
                bool active = selected.Contains(row.Id);
                var item = items[row.Id];
                bool match = scope.Selected switch { 1 => active, 2 => row.Changed, 3 => row.Invalid, _ => true };
                item.Visible = match && ContentEditorControls.Matches(words, row.Number, $"{row.Name} {row.Context}");
                if (item.Visible) visible.Add(row.Id);
                item.SetChecked(0, active);
                item.SetCustomBgColor(0, active ? new Color("335f59") : new Color("354251"));
                item.SetCustomColor(4, row.Invalid ? new("ffb4a8") : active && row.Changed ? new("91e4bd") : ContentEditorStyle.Muted);
                string note = row.Note.Length > 0 ? row.Note : !active ? "未选中" : row.Changed ? "将修改" : "无变化";
                item.SetText(5, note);
                item.SetTooltipText(5, note);
                if (!active) continue;
                if (!item.Visible) hidden++;
                if (row.Invalid) invalid++;
                if (row.Changed) changed++;
            }
            string counts = $"显示 {visible.Count} / {items.Count}　已选 {selected.Count}（含隐藏 {hidden}）　将修改 {changed} 项";
            Message(counts + (invalid > 0 ? $"　有 {invalid} 项超出范围，请调整或取消选择。" : "　整批可一次撤销。"), invalid > 0);
        }
        void Refresh()
        {
            var selectedField = Field();
            table.Visible = !selectedField.IsToggle;
            var mode = selectedField.IsToggle ? BatchOperation.Set : (BatchOperation)operation.GetSelectedId();
            value.Visible = !selectedField.IsToggle && mode != BatchOperation.Fill;
            long number = operation.GetSelectedId();
            if (value.Visible && (!long.TryParse(value.Text, out number) || number is < -(long)uint.MaxValue or > uint.MaxValue))
            {
                preview = null;
                foreach (var item in items.Values)
                {
                    item.SetText(4, "—");
                    item.SetCustomColor(4, ContentEditorStyle.Muted);
                    item.SetText(5, "");
                    item.SetTooltipText(5, "");
                }
                Message("请填写有效整数。增减可使用负数。", true);
                return;
            }
            preview = selectedField.Preview(mode, number);
            foreach (var row in preview.Rows)
            {
                if (!items.TryGetValue(row.Id, out var item))
                {
                    item = results.CreateItem(root);
                    items.Add(row.Id, item);
                    if (current == row.Id) selected.Add(row.Id);
                    item.SetMetadata(0, row.Id);
                    item.SetCellMode(0, TreeItem.TreeCellMode.Check);
                    item.SetEditable(0, true);
                    item.SetText(1, $"{row.Name}  #{row.Number}");
                    item.SetTooltipText(1, $"{row.Name}  #{row.Number}");
                    item.SetText(2, row.Context);
                    item.SetTooltipText(2, row.Context);
                }
                item.SetText(3, row.Before);
                item.SetText(4, row.After);
            }
            Filter();
        }
        void ChangeField()
        {
            var selectedField = Field();
            operation.TooltipText = selectedField.IsToggle ? "仅对选中的武将授予或移除这项兵法。" :
                "增减可填负数。乘以百分比后四舍五入，例如 120 表示原值的 120%。";
            int previous = operation.ItemCount > 0 ? operation.GetSelectedId() : -1;
            operation.Clear();
            if (selectedField.IsToggle)
            {
                operation.AddItem("学会", 1);
                operation.AddItem("移除", 0);
            }
            else
            {
                operation.AddItem("增减", (int)BatchOperation.Add);
                operation.AddItem("设为", (int)BatchOperation.Set);
                operation.AddItem("乘以 %", (int)BatchOperation.Percent);
                if (selectedField.CanFill) operation.AddItem("填至上限", (int)BatchOperation.Fill);
            }
            int index = previous >= 0 ? operation.GetItemIndex(previous) : -1;
            if (index >= 0) operation.Select(index);
            Refresh();
        }
        void ChangeGroup()
        {
            operation.Clear();
            field.Clear();
            for (int i = 0; i < fields.Count; i++)
                if (fields[i].IsToggle == (group.Selected == 1)) field.AddItem(fields[i].Name, i);
            ChangeField();
        }
        group.ItemSelected += _ => ChangeGroup();
        field.ItemSelected += _ => ChangeField();
        operation.ItemSelected += _ =>
        {
            if (!Field().IsToggle) value.Text = operation.GetSelectedId() == (int)BatchOperation.Percent ? "100" : "0";
            Refresh();
        };
        value.TextChanged += _ => Refresh();
        search.TextChanged += _ => Filter();
        scope.ItemSelected += _ => Filter();
        results.ItemEdited += () =>
        {
            var item = results.GetEdited();
            int id = item.GetMetadata(0).AsInt32();
            if (item.IsChecked(0)) selected.Add(id); else selected.Remove(id);
            Filter();
        };
        dialog.Confirmed += () =>
        {
            if (preview is null || dialog.GetOkButton().Disabled || dialog.IsQueuedForDeletion()) return;
            try { preview.Apply(selected); }
            catch (Exception error) { Message(error.Message, true); return; }
            dialog.QueueFree();
            applied(changed);
        };
        dialog.Canceled += dialog.QueueFree;
        ContentEditorControls.AttachDialog(owner, dialog);
        dialog.PopupCenteredClamped(new(940, 590), 0.93f);
        ChangeGroup();
        if (current is int id && items.TryGetValue(id, out var first)) results.ScrollToItem(first);
        search.GrabFocus();
    }

    private static void ShowTable(Window owner, BatchTable table, int count, Action<int> applied)
    {
        var dialog = new ConfirmationDialog { Title = $"表格编辑 · 已选 {count} 项", Name = "EditTable",
            OkButtonText = "应用到草稿", CancelButtonText = "返回", Exclusive = true, DialogHideOnOk = false };
        var layout = new VBoxContainer();
        layout.AddThemeConstantOverride("separation", 10);
        dialog.AddChild(layout);
        var header = new HBoxContainer();
        layout.AddChild(header);
        header.AddChild(new Label { Text = "复制到表格软件，修改后用 Ctrl+A、Ctrl+V 粘回", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        var editor = new TextEdit { Name = "TableText", Text = table.Template, SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            WrapMode = TextEdit.LineWrappingMode.None };
        ContentEditorControls.ActionButton(header, "复制表格", () =>
        {
            editor.GrabFocus();
            editor.SelectAll();
            editor.Copy();
        }, "CopyTable");
        ContentEditorControls.ActionButton(header, "还原表格", () =>
        {
            editor.GrabFocus();
            editor.SelectAll();
            editor.InsertTextAtCaret(table.Template);
        }, "ResetTable");
        layout.AddChild(new Label { Text = "保留 ID 和要修改的列。名称只用于核对，空白单元格沿用草稿值。列之间用制表符分隔。",
            ClipText = true, Modulate = ContentEditorStyle.Muted });
        layout.AddChild(editor);
        var review = new HBoxContainer();
        review.AddThemeConstantOverride("separation", 12);
        layout.AddChild(review);
        var status = new Label { Name = "TableStatus", AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Pass, MaxLinesVisible = 2 };
        var results = new Tree { Name = "TablePreview", HideRoot = true, Columns = 3, ColumnTitlesVisible = true,
            SelectMode = Tree.SelectModeEnum.Row, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        results.SetColumnTitle(0, "行");
        results.SetColumnExpand(0, false);
        results.SetColumnCustomMinimumWidth(0, 62);
        results.SetColumnTitle(1, "名称与 ID");
        results.SetColumnTitle(2, "修改内容");
        results.SetColumnExpandRatio(2, 3);
        for (int i = 0; i < 3; i++) results.SetColumnTitleAlignment(i, HorizontalAlignment.Left);
        layout.AddChild(results);
        EditorListNavigation.Bind(results);
        string? reviewedText = null;
        TablePreview? preview = null;
        void Message(string value, bool error = false)
        {
            status.Text = status.TooltipText = value;
            status.Modulate = error ? new("ffb4a8") : ContentEditorStyle.Muted;
            dialog.GetOkButton().Disabled = error || preview is null || preview.Rows.Count == 0;
        }
        void Clear()
        {
            results.Clear();
            reviewedText = null;
            preview = null;
            Message("修改后点击预览，整批应用后可一次撤销。");
        }
        void Preview()
        {
            Clear();
            try
            {
                reviewedText = editor.Text;
                preview = table.Preview(reviewedText);
                var root = results.CreateItem();
                foreach (var change in preview.Rows)
                {
                    var item = results.CreateItem(root);
                    item.SetText(0, change.Line.ToString());
                    item.SetText(1, $"{change.Name}  #{change.Number}");
                    item.SetText(2, change.Difference);
                    item.SetTooltipText(2, change.Difference);
                }
                Message(preview.Rows.Count == 0 ? "表格与草稿相同。" : $"将修改 {preview.Rows.Count} 项。请核对下方变化。");
            }
            catch (InvalidDataException error) { Message(error.Message, true); }
        }
        ContentEditorControls.ActionButton(review, "预览修改", Preview, "PreviewTable");
        review.AddChild(status);
        editor.TextChanged += () => { if (editor.Text != reviewedText) Clear(); };
        dialog.Confirmed += () =>
        {
            if (dialog.IsQueuedForDeletion() || dialog.GetOkButton().Disabled || preview is null) return;
            if (editor.Text != reviewedText) { Clear(); return; }
            try { preview.Apply(); }
            catch (Exception error) { Message(error.Message, true); return; }
            dialog.QueueFree();
            applied(preview.Rows.Count);
        };
        dialog.Canceled += dialog.QueueFree;
        ContentEditorControls.AttachDialog(owner, dialog);
        Clear();
        dialog.PopupCenteredClamped(new(846, 500), 0.94f);
        editor.GrabFocus();
    }
}
