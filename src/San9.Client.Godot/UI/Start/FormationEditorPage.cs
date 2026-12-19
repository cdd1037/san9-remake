using System.Text.Json;
using Godot;
using San9.Application.Authoring;
using San9.Content.Images;
using San9.Content.Packages;
using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Client.Godot;

/// <summary>Formation subpage. The parent owns loading, save, close and the shared draft.</summary>
public partial class FormationEditorPage : SharedDataEditorPage
{
    public TextureService? Service { get; init; }
    private string? _patternKey;
    private PngImage? _pattern;
    private const int PositionsTab = 3, DataTab = 5;
    private readonly List<int> _visible = [];
    private ItemList _list = null!;
    private LineEdit _search = null!;
    internal override LineEdit Search => _search;
    private string _filter = "";
    private Button _restore = null!;
    private TabContainer _tabs = null!;
    private LineEdit _title = null!;
    private Label _changed = null!;
    private HSplitContainer _split = null!;
    private FormationEditorPreview _preview = null!;
    private FormationEditorPreview? _positionEditor;
    private EditorJsonField? _json;
    private int? _current;
    internal override int? SelectedId => _current;
    private int _generation;
    private bool _building, _rawDirty;
    private SharedCatalogActions _actions = null!;
    private Button _copyTechnology = null!;
    public override void Activate() { if (IsNodeReady() && !HasPendingChanges) RefreshAfterSave(); }
    public override bool HasPendingChanges => _rawDirty || _actions.Busy;
    public override bool CommitPending() => !_actions.Busy && CommitJson();
    public override void RefreshAfterSave() { RefreshList(); ShowCurrent(); }
    public override void Saved() { if (IsVisibleInTree()) { RefreshList(); UpdateHeading(); } }
    private static JsonSerializerOptions EditorJson => ScenarioContentFiles.EditorJsonOptions;

    public override void _Ready()
    {
        _split = new HSplitContainer { SizeFlagsVertical = SizeFlags.ExpandFill, SplitOffsets = [230] }; AddChild(_split); _split.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var sidebar = ContentEditorControls.Sidebar(_split);
        _actions = new()
        {
            Page = this, Subject = "阵形", Identity = "Formation", Current = () => _current,
            CanDelete = Workspace.IsCreatedFormation, EntryName = id => Workspace.GetFormationCatalog(id).Name,
            Create = async (id, token) => (await Workspace.CreateFormationAsync(id, token)).Id,
            Delete = (id, token) => Workspace.DeleteFormationAsync(id, removeCompatibility: true, token), Commit = CommitJson,
            DeleteImpact = id =>
            {
                var tactics = Workspace.FormationCompatibilityNames(id);
                return tactics.Length == 0 ? null : $"删除将同时解除 {tactics.Length} 项兵法的阵形适配。\n{string.Join('、', tactics)}";
            },
            Select = SelectEntry
        };
        sidebar.AddChild(_actions);
        _copyTechnology = Button(sidebar, "连同技术复制", () =>
        {
            if (_current is int id)
                _ = _actions.CreateRelated(async token => (await Workspace.CopyFormationWithTechnologyAsync(id, token)).Id,
                    "已创建阵形和独立技术。请在兵法页调整新技术，并为武将或势力授予该技术。");
        }, "CopyFormationWithTechnology");
        _copyTechnology.SizeFlagsHorizontal = SizeFlags.Fill;
        _copyTechnology.TooltipText = "同时复制出征所需技术，并更新副本中指向原技术的学习条件。普通复制沿用原技术。";
        _search = new LineEdit { PlaceholderText = "搜索阵形、船型或 ID", ClearButtonEnabled = true, Name = "FormationSearch" }; sidebar.AddChild(_search);
        _search.TextChanged += value =>
        {
            if (!CommitJson()) { _search.Text = _filter; return; }
            _filter = value;
            int? previous = _current;
            RefreshList();
            if (previous != _current) ShowCurrent();
        };
        _list = new ItemList { SizeFlagsVertical = SizeFlags.ExpandFill, Name = "FormationList" }; sidebar.AddChild(_list);
        _list.ItemSelected += index => Select(_visible[(int)index]);
        ContentEditorControls.BindListKeys(_search, _list, index => Select(_visible[index]));
        _search.TextSubmitted += _ => { if (_current is not null) _list.GrabFocus(); };
        _restore = Button(sidebar, "恢复打开时的值", () =>
        {
            if (_current is not int id || !CanProcess()) return;
            ApplyMilitaryEdit(() => Workspace.RestoreFormation(id), () =>
            {
                _rawDirty = false;
                RefreshAfterSave();
                Status("已恢复，尚未保存。");
            });
        }, "RestoreFormation");
        _restore.SizeFlagsHorizontal = SizeFlags.Fill;
        var body = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new(600, 0) }; body.AddThemeConstantOverride("separation", 12); _split.AddChild(body);
        var hero = new HBoxContainer(); hero.AddThemeConstantOverride("separation", 12); body.AddChild(hero);
        _title = new LineEdit { Name = "FormationName", PlaceholderText = "阵形名称", TooltipText = "名称",
            SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        _title.AddThemeFontSizeOverride("font_size", 20); hero.AddChild(_title);
        _title.TextChanged += value =>
        {
            if (_building || !CanProcess() || _current is not int id) return;
            Workspace.SetFormationCatalog(Workspace.GetFormationCatalog(id) with { Name = value });
            if (!ContentEditorControls.Matches(ContentEditorControls.SearchTerms(_filter), DisplayNumber(id), value)) _filter = _search.Text = "";
            RefreshList(); UpdateHeading();
        };
        _changed = new Label { Text = "*", Visible = false }; hero.AddChild(_changed);
        AddReferenceButton(hero);
        _preview = new FormationEditorPreview { CustomMinimumSize = new(158, 82), MouseFilter = MouseFilterEnum.Ignore }; hero.AddChild(_preview);
        _tabs = new TabContainer { SizeFlagsVertical = SizeFlags.ExpandFill, Name = "FormationPages" }; body.AddChild(_tabs);
        _tabs.TabChanged += index =>
        {
            if (_building) return;
            if (!_rawDirty || index == DataTab) { ShowTab((int)index); return; }
            if (!CommitJson()) { _building = true; _tabs.CurrentTab = DataTab; _building = false; }
            else ShowCurrent();
        };
        _current = Workspace.Formations.FirstOrDefault()?.Id;
        _title.Editable = _current is not null;
        RefreshList(); ShowCurrent();
    }

    private void RefreshList()
    {
        if (_building) return;
        _building = true; _list.Clear(); _visible.Clear();
        var terms = ContentEditorControls.SearchTerms(_filter);
        foreach (var formation in Workspace.Formations)
        {
            string name = Workspace.FormationNames.GetValueOrDefault(formation.Id, $"阵形 {formation.Id}");
            if (!ContentEditorControls.Matches(terms, DisplayNumber(formation.Id), name)) continue;
            _visible.Add(formation.Id); _list.AddItem(name + (Workspace.IsFormationChanged(formation.Id) ? "  *" : ""));
            _list.SetItemMetadata(_visible.Count - 1, formation.Id);
            _list.SetItemTooltip(_visible.Count - 1, $"{name} · {IdentityTooltip(formation.Id)}");
        }
        int row = _current is int selected ? _visible.IndexOf(selected) : -1;
        if (row < 0 && _visible.Count > 0) row = 0;
        _current = row < 0 ? null : _visible[row];
        if (row >= 0) { _list.Select(row); _list.EnsureCurrentIsVisible(); }
        _restore.Disabled = _current is null;
        _title.PlaceholderText = _current is null ? "没有匹配的阵形" : "阵形名称";
        _building = false;
    }

    internal override void SelectObject(int id) => SelectEntry(id);

    private void SelectEntry(int? id)
    {
        _current = id ?? Workspace.Formations.FirstOrDefault()?.Id;
        _filter = _search.Text = "";
        RefreshList();
        if (_current is not null) _list.EnsureCurrentIsVisible();
        ShowCurrent();
    }

    private void Select(int id)
    {
        if (_building || !CanProcess() || id == _current) return;
        if (!CommitJson()) { RefreshList(); return; }
        _current = id; ShowCurrent();
    }

    private void ShowCurrent()
    {
        int tab = Math.Max(0, _tabs.CurrentTab);
        _building = true; _generation++; _json = null; _positionEditor = null;
        foreach (Node child in _tabs.GetChildren()) { _tabs.RemoveChild(child); child.QueueFree(); }
        _title.Editable = _current is not null; _preview.Visible = _current is not null;
        RefreshReferenceButton();
        if (_current is not int id)
        {
            _title.Text = ""; _changed.Visible = false; _copyTechnology.Disabled = true; _building = false; _actions.Refresh(); return;
        }
        foreach (string title in new[] { "基础", "战斗", "兵法与特性", "阵位", "关联规则", "完整数据" })
            _tabs.AddChild(new ScrollContainer { Name = title, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled });
        _tabs.CurrentTab = tab;
        ShowTab(tab);
        _building = false; UpdateHeading();
    }

    private void ShowTab(int index)
    {
        if (_current is not int id) return;
        var scroll = (ScrollContainer)_tabs.GetTabControl(index);
        if (scroll.GetChildCount() != 0) return;
        var page = ContentEditorControls.PageBody(scroll);
        if (index is PositionsTab or DataTab)
            page.GetParent<MarginContainer>().SizeFlagsVertical = SizeFlags.ExpandFill;
        var rule = Workspace.GetFormation(id);
        switch (index)
        {
            case 0: BuildBasics(rule, page); break;
            case 1: BuildCombat(rule, page); break;
            case 2: BuildTactics(rule, page); break;
            case PositionsTab: BuildPositions(rule, page); break;
            case 4: BuildLinks(rule, page); break;
            case DataTab: BuildJson(rule, page); break;
        }
    }

    private void UpdateHeading()
    {
        _actions.Refresh();
        if (_current is not int id) return;
        var rule = Workspace.GetFormation(id);
        _copyTechnology.Disabled = !Workspace.HasEditableTechnology(id);
        string name = Workspace.FormationNames.GetValueOrDefault(id, $"阵形 {id}");
        if (_title.Text != name)
        {
            bool building = _building; _building = true; _title.Text = name; _building = building;
        }
        _changed.Visible = Workspace.IsFormationChanged(id) || _rawDirty;
        var presentation = Workspace.GetFormationCatalog(id).Presentation;
        if (_patternKey != presentation?.PatternKey)
        {
            _patternKey = presentation?.PatternKey;
            _pattern = _patternKey is null ? null : ReadPattern(_patternKey);
        }
        _preview.SetFormation(rule, presentation, _pattern);
        _positionEditor?.SetFormation(rule, presentation, _pattern);
    }

    private void Edit(int id, Func<FormationRule, FormationRule> change, bool rebuild = false, string? message = null)
    {
        if (_building || !CanProcess() || _current != id) return;
        var current = Workspace.GetFormation(id);
        var edited = change(current);
        if (ReferenceEquals(edited, current)) return;
        ApplyMilitaryEdit(() => Workspace.SetFormation(edited), () =>
        {
            RefreshList();
            UpdateHeading();
            if (rebuild) ShowCurrent();
            else if (_json is not null)
            {
                _building = true;
                _json.LoadText(JsonSerializer.Serialize(Workspace.GetFormation(id), EditorJson));
                _building = false;
            }
            if (message is not null) Status(message);
        }, ShowCurrent);
    }

    private bool CommitJson()
    {
        if (!_rawDirty || _json is null || _current is not int id) return true;
        FormationRule rule;
        try
        {
            rule = JsonSerializer.Deserialize<FormationRule>(_json.Text, EditorJson) ?? throw new InvalidDataException("阵形数据为空。");
            if (rule.Id != id) throw new InvalidDataException("请保留当前阵形的身份 ID。");
            var current = Workspace.GetFormation(id);
            if (ContentComparison.Equal(current, rule))
            {
                _rawDirty = false;
                UpdateHeading();
                return true;
            }
            FormationLayout.ValidateChange(current, rule);
        }
        catch (Exception error) { Status("完整数据尚未应用。" + _json.Explain(error), true); return false; }
        return ApplyMilitaryEdit(() => Workspace.SetFormation(rule), () =>
        {
            _rawDirty = false;
            _positionEditor = null;
            // A header command can commit JSON without switching tabs. Discard stale forms, never the active text.
            for (int i = 0; i < _tabs.GetTabCount(); i++)
            {
                if (i == DataTab) continue;
                var scroll = _tabs.GetTabControl(i);
                foreach (Node child in scroll.GetChildren()) { scroll.RemoveChild(child); child.QueueFree(); }
            }
            RefreshList();
            UpdateHeading();
            Status("已应用，尚未保存。");
        }, errorPrefix: "完整数据尚未应用。");
    }

    private Action<T> Guard<T>(Action<T> action)
    {
        int generation = _generation;
        return value => { if (!_building && CanProcess() && generation == _generation) action(value); };
    }

    private static Button Button(Node parent, string title, Action action, string name = "") =>
        ContentEditorControls.ActionButton(parent, title, action, name);

}
