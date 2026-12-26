using Godot;

namespace San9.Client.Godot;

/// <summary>Search, selection and guarded fields for shared definition pages.</summary>
public abstract partial class SharedCatalogEditorPage : SharedDataEditorPage
{
    protected VBoxContainer Form = null!;
    protected int? Current;
    internal override int? SelectedId => Current;
    private ItemList _list = null!;
    private LineEdit _search = null!;
    internal override LineEdit Search => _search;
    private Button _restore = null!;
    private Label? _title;
    private LineEdit? _name;
    private Label _changed = null!;
    private readonly List<int> _visible = [];
    private bool _building;
    private int _generation;
    protected abstract string Subject { get; }
    protected abstract IEnumerable<(int Id, string Name)> Entries { get; }
    protected virtual Action<int, string>? Rename => null;
    protected virtual bool CanRename(int id) => true;
    protected virtual bool ScrollForm => true;
    protected virtual string RestoreText => "恢复打开时的值";
    protected virtual string RestoreTooltip => "";
    protected bool IsFiltering => _search is { Text.Length: > 0 };
    protected virtual void BuildSidebarActions(VBoxContainer sidebar) { }
    protected virtual void RefreshActions() { }
    protected virtual ItemList CreateList() => new();
    protected abstract bool Changed(int id);
    protected abstract void Restore(int id);
    protected abstract void BuildForm(int id);
    protected virtual void RestoreSelected(int id)
    {
        try
        {
            Restore(id);
            CompleteRestore();
        }
        catch (InvalidDataException error) { Status(error.Message, true); }
    }

    protected void CompleteRestore()
    {
        RefreshAfterSave();
        Status("已恢复，尚未保存。");
    }
    public override bool HasPendingChanges => false;
    public override bool CommitPending() => true;
    public override void RefreshAfterSave() { RefreshList(); ShowCurrent(); }
    public override void Saved() { if (IsVisibleInTree()) RefreshList(); }
    public override void Activate() { if (IsNodeReady()) { RefreshList(); ShowCurrent(); } }

    public override void _Ready()
    {
        var split = new HSplitContainer { SplitOffsets = [230] }; AddChild(split);
        split.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var side = ContentEditorControls.Sidebar(split);
        BuildSidebarActions(side);
        _search = new LineEdit { PlaceholderText = $"搜索{Subject}或 ID", ClearButtonEnabled = true, Name = GetType().Name.Replace("EditorPage", "", StringComparison.Ordinal) + "Search" }; side.AddChild(_search);
        _search.TextChanged += _ =>
        {
            int? previous = Current;
            RefreshList();
            if (previous != Current) ShowCurrent();
        };
        _list = CreateList(); _list.SizeFlagsVertical = SizeFlags.ExpandFill;
        _list.Name = GetType().Name.Replace("EditorPage", "", StringComparison.Ordinal) + "List"; side.AddChild(_list);
        void Select(int index)
        {
            if (!_building && CanProcess() && Current != _visible[index]) { Current = _visible[index]; ShowCurrent(); }
        }
        _list.ItemSelected += index => Select((int)index);
        ContentEditorControls.BindListKeys(_search, _list, Select);
        _search.TextSubmitted += _ => { if (Current is not null) _list.GrabFocus(); };
        _restore = new Button { Text = RestoreText, TooltipText = RestoreTooltip, CustomMinimumSize = new(0, 34) }; side.AddChild(_restore);
        _restore.Pressed += () => { if (Current is int id && CanProcess()) RestoreSelected(id); };
        var body = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new(600, 0) }; body.AddThemeConstantOverride("separation", 12); split.AddChild(body);
        var heading = new HBoxContainer(); heading.AddThemeConstantOverride("separation", 12); body.AddChild(heading);
        if (Rename is { } rename)
        {
            _name = new LineEdit { Name = GetType().Name.Replace("EditorPage", "", StringComparison.Ordinal) + "Name",
                PlaceholderText = "名称", TooltipText = "名称", SizeFlagsHorizontal = SizeFlags.ExpandFill };
            _name.AddThemeFontSizeOverride("font_size", 20); heading.AddChild(_name);
            _name.TextChanged += value =>
            {
                if (!_building && CanProcess() && Current is int id) { rename(id, value); RefreshCurrent(); }
            };
        }
        else
        {
            _title = new Label { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            _title.AddThemeFontSizeOverride("font_size", 20); heading.AddChild(_title);
        }
        _changed = new Label { Text = "*", Visible = false }; heading.AddChild(_changed);
        if (Kind is not null) AddReferenceButton(heading);
        if (ScrollForm)
        {
            var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
            body.AddChild(scroll); Form = ContentEditorControls.PageBody(scroll);
        }
        else
        {
            Form = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill }; body.AddChild(Form);
        }
        Current = Entries.Select(e => (int?)e.Id).FirstOrDefault(); RefreshList(); ShowCurrent();
    }
    private void RefreshList()
    {
        _building = true; _list.Clear(); _visible.Clear();
        var terms = ContentEditorControls.SearchTerms(_search.Text);
        foreach (var (id, name) in Entries)
        {
            if (!ContentEditorControls.Matches(terms, DisplayNumber(id), name)) continue;
            _visible.Add(id); _list.AddItem(name + (Changed(id) ? "  *" : ""));
            _list.SetItemMetadata(_visible.Count - 1, id);
            _list.SetItemTooltip(_visible.Count - 1, $"{name} · {IdentityTooltip(id)}");
        }
        int row = Current is int selected ? _visible.IndexOf(selected) : -1;
        if (row < 0 && _visible.Count > 0) row = 0;
        Current = row < 0 ? null : _visible[row];
        if (row >= 0) { _list.Select(row); _list.EnsureCurrentIsVisible(); }
        _building = false;
        UpdateHeading();
    }
    private void UpdateHeading()
    {
        RefreshReferenceButton();
        _restore.Disabled = Current is null;
        string name = Current is int id ? Entries.First(e => e.Id == id).Name : "";
        _changed.Visible = Current is int selected && Changed(selected);
        if (_name is not null)
        {
            _name.Editable = Current is int current && CanRename(current);
            _name.PlaceholderText = Current is null ? "没有匹配的" + Subject : "名称";
            if (_name.Text != name)
            {
                bool building = _building; _building = true; _name.Text = name; _building = building;
            }
        }
        else _title!.Text = Current is not null ? name : "没有可编辑的" + Subject;
        RefreshActions();
    }
    private void ShowCurrent()
    {
        _building = true; _generation++;
        ContentEditorControls.ClearChildren(Form);
        if (Current is int id) BuildForm(id);
        _building = false; UpdateHeading();
    }
    protected Action<T> Guard<T>(Action<T> action)
    {
        int generation = _generation;
        return value => { if (!_building && CanProcess() && generation == _generation) { action(value); RefreshCurrent(); } };
    }
    private void RefreshCurrent()
    {
        if (Current is int id)
        {
            string name = Entries.First(e => e.Id == id).Name;
            if (IsFiltering && !ContentEditorControls.Matches(ContentEditorControls.SearchTerms(_search.Text), DisplayNumber(id), name))
            {
                _search.Text = "";
                RefreshList();
                return;
            }
            int row = _visible.IndexOf(id);
            if (row >= 0)
            {
                _list.SetItemText(row, name + (Changed(id) ? "  *" : ""));
                _list.SetItemTooltip(row, $"{name} · {IdentityTooltip(id)}");
            }
        }
        UpdateHeading();
    }
    protected GridContainer Section(string title, string tooltip = "") => ContentEditorControls.ProfileGrid(Form, title, tooltip: tooltip);
    protected HFlowContainer Options(string title, string tooltip = "") => ContentEditorControls.ButtonGroup(Form, title, tooltip);
    protected void TextField(string title, string value, Action<string> changed, bool multiline = false, string name = "") =>
        ContentEditorControls.AddText(Form, title, value, Guard(changed), multiline, name);

    protected void Number(Node parent, string title, double value, double min, double max, Action<double> changed, string name = "", string tooltip = "")
    {
        ContentEditorControls.Caption(parent, title);
        ContentEditorControls.NumericInput(parent, value, min, max, Guard(changed), name, tooltip);
    }
    protected void Toggle(Node parent, string title, bool value, Action<bool> changed, string name = "", string tooltip = "")
    {
        ContentEditorControls.Toggle(parent, title, value, Guard(changed), name, tooltip);
    }
    protected void Choice(Node parent, string title, IReadOnlyList<string> labels, int selected, Action<int> changed, string tooltip = "")
    {
        ContentEditorControls.Choices(parent, title, labels, selected, Guard(changed), tooltip: tooltip);
    }
    internal override void SelectObject(int id) => SelectEntry(id);

    protected void SelectEntry(int? id)
    {
        Current = id ?? Entries.Select(e => (int?)e.Id).FirstOrDefault();
        _search.Text = ""; RefreshList(); if (Current is not null) _list.EnsureCurrentIsVisible(); ShowCurrent();
    }

    protected void Rebuild() => ShowCurrent();
}
