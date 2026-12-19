using Godot;

namespace San9.Client.Godot;

/// <summary>A named reference with a searchable, single-selection dialog.</summary>
internal static class SearchableReferenceField
{
    public static Button Add<T>(Node parent, string title, IReadOnlyList<(string Label, T Value)> candidates,
        T current, Action<T> changed, string name, string tooltip, string unavailableLabel = "当前引用不可用", bool showCaption = true,
        bool keepFirstVisible = true, Func<int, int>? displayNumber = null)
    {
        var label = candidates.FirstOrDefault(c => EqualityComparer<T>.Default.Equals(c.Value, current)).Label;
        return Add(parent, title, () => candidates, current, label ?? unavailableLabel, changed, name, tooltip, showCaption, keepFirstVisible, displayNumber);
    }

    public static Button Add<T>(Node parent, string title, Func<IReadOnlyList<(string Label, T Value)>> choices,
        T current, string currentLabel, Action<T> changed, string name, string tooltip, bool showCaption = true,
        bool keepFirstVisible = true, Func<int, int>? displayNumber = null)
    {
        if (showCaption) ContentEditorControls.Caption(parent, title);
        var button = new Button
        {
            Name = name, Alignment = HorizontalAlignment.Left,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, CustomMinimumSize = new(112, 34),
            ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        void UpdateLabel(string label)
        {
            button.Text = label;
            button.TooltipText = button.Text + "\n" + tooltip;
        }
        UpdateLabel(currentLabel); parent.AddChild(button);
        button.Pressed += () =>
        {
            var candidates = choices();
            var dialog = new ConfirmationDialog
            { Title = "选择" + title, OkButtonText = "确定", CancelButtonText = "取消", Exclusive = true };
            var column = new VBoxContainer(); column.AddThemeConstantOverride("separation", 10); dialog.AddChild(column);
            var search = new LineEdit { PlaceholderText = "搜索名称或 ID，↑ ↓ 选择，回车确认", ClearButtonEnabled = true,
                Name = name + "Search" }; column.AddChild(search);
            var list = new ItemList
            { CustomMinimumSize = new(360, 100), SizeFlagsVertical = Control.SizeFlags.ExpandFill, Name = name + "Candidates" };
            column.AddChild(list);
            var visible = new List<int>();
            int pending = -1;
            void Refresh()
            {
                visible.Clear(); list.Clear(); pending = -1;
                var terms = ContentEditorControls.SearchTerms(search.Text);
                for (int i = 0; i < candidates.Count; i++)
                {
                    bool match = ContentEditorControls.Matches(terms, candidates[i].Value is int id ? displayNumber?.Invoke(id) ?? id : null, candidates[i].Label);
                    if (!match && !(keepFirstVisible && i == 0)) continue;
                    visible.Add(i); list.AddItem(candidates[i].Label);
                    if (terms.Length == 0 ? EqualityComparer<T>.Default.Equals(candidates[i].Value, current) : match && pending < 0)
                        pending = i;
                }
                if (pending < 0 && terms.Length > 0) { list.Clear(); visible.Clear(); }
                dialog.GetOkButton().Disabled = pending < 0;
                if (pending >= 0) { list.Select(visible.IndexOf(pending)); list.EnsureCurrentIsVisible(); }
            }
            void Apply()
            {
                if (pending < 0 || dialog.IsQueuedForDeletion()) return;
                var choice = candidates[pending];
                dialog.QueueFree();
                if (EqualityComparer<T>.Default.Equals(choice.Value, current)) return;
                current = choice.Value; UpdateLabel(choice.Label);
                changed(choice.Value);
            }
            void Select(int index) { pending = visible[index]; dialog.GetOkButton().Disabled = false; }
            ContentEditorControls.BindListKeys(search, list, Select);
            search.TextChanged += _ => Refresh();
            search.TextSubmitted += _ => Apply();
            list.ItemSelected += index => Select((int)index);
            list.ItemActivated += index => { pending = visible[(int)index]; Apply(); };
            dialog.Confirmed += Apply; dialog.Canceled += () => dialog.QueueFree();
            ContentEditorControls.AttachDialog(button, dialog);
            Refresh();
            int rows = Math.Clamp(candidates.Count, 4, 13);
            dialog.PopupCenteredClamped(new(540, 124 + rows * 27), 0.9f);
            search.GrabFocus();
        };
        return button;
    }
}
