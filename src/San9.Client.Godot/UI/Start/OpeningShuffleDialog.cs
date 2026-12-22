using System.Globalization;
using Godot;
using San9.Application.Authoring;
using San9.Application.Presentation;
using San9.Content.Authoring;
using San9.Content.Interface;

namespace San9.Client.Godot;

/// <summary>Keep a complete, separate opening draft until the player accepts the preview.</summary>
public partial class OpeningShuffleDialog : ModalView
{
    public NewGameDraft Draft { get; init; } = null!;
    public OpeningMapDefinition Geography { get; init; } = null!;
    public OpeningTextures Opening { get; init; } = null!;
    public Action<NewGameDraft?> Closed { get; init; } = null!;
    private readonly GameTextPresenter _text = new();
    private readonly Dictionary<int, int> _owners = [];
    private readonly Dictionary<int, string> _cities = [];
    private readonly List<(InformationActionButton Button, Func<OpeningShuffle, bool> Active)> _choices = [];
    private readonly List<Label> _names = [];
    private readonly HashSet<int> _eligible = [];
    private OpeningMapView _map = null!;
    private readonly Control _highlight = new() { MouseFilter = MouseFilterEnum.Ignore };
    private NewGameDraft _preview = null!;
    private ScenarioForceSelection _selection = null!;
    private OpeningShuffle Options => _preview.Setup.Shuffle;
    private LineEdit _seed = null!;
    private Label _force = null!, _city = null!, _total = null!, _page = null!, _hint = null!, _summary = null!;
    private InformationActionButton _pin = null!, _unpin = null!, _previous = null!, _next = null!, _confirm = null!;
    private int _current, _pageIndex;
    private string[] _roster = [];
    private string _prompt = "";

    internal static string Summary(OpeningShuffle options)
    {
        var parts = new List<string>();
        if (options.Territories) parts.Add("国替");
        if (options.Officers != OfficerShuffle.Off)
            parts.Add(options.Officers == OfficerShuffle.OriginalSize ? "将替·原规模" : "将替·均分");
        if (options.FixedForceIds.Length > 0) parts.Add($"固定 {options.FixedForceIds.Length} 家");
        return string.Join("　", parts);
    }

    public override void _Ready()
    {
        Size = new(1024, 768);
        MouseFilter = MouseFilterEnum.Stop;
        _preview = Draft;
        _selection = Draft.Selection();
        _eligible.UnionWith(Draft.Source.Forces.Where(f => !f.IsDormant && !f.IsBarbarian).Select(f => f.Id));
        foreach (var place in Draft.Source.Settlements.Where(s => Geography.Cities.ContainsKey(s.Id)))
            _cities[place.Id] = Draft.Text.Resolve(place.NameKey);
        _current = _selection.Forces.FirstOrDefault(f => Draft.PlayerForceIds.Contains(f.Id))?.Id
            ?? _selection.Forces.FirstOrDefault(f => _eligible.Contains(f.Id))?.Id ?? _selection.Forces.First().Id;
        _map = new OpeningMapView { Definition = Geography, Textures = Opening.Art, SelectionTextures = Opening.Skin,
            Position = new(108, 112), CityColors = _selection.CityColors,
            Targets = _cities.Keys.ToDictionary(city => city),
            Hovered = Hover, Activated = city => { if (_owners.TryGetValue(city, out int owner)) SelectForce(owner); } };
        AddChild(_map);
        _highlight.Draw += DrawCurrentForce;
        _map.AddChild(_highlight);
        Caption("开局重排", 84, 40, 128, 24);
        Caption("国替", 240, 44, 48);
        Choice("关闭", 292, 64, o => !o.Territories, o => o with { Territories = false });
        Choice("换地", 360, 64, o => o.Territories, o => o with { Territories = true });
        Caption("将替", 448, 44, 48);
        Choice("关闭", 500, 64, o => o.Officers == OfficerShuffle.Off, o => o with { Officers = OfficerShuffle.Off });
        Choice("原规模", 568, 88, o => o.Officers == OfficerShuffle.OriginalSize, o => o with { Officers = OfficerShuffle.OriginalSize });
        Choice("人数均分", 660, 100, o => o.Officers == OfficerShuffle.EqualSize, o => o with { Officers = OfficerShuffle.EqualSize });
        ActionButton("恢复原状", 791, 44, 108, () => UpdatePreview(OpeningShuffle.None));

        _force = Caption("", 708, 120, 204, 20, "ffdf85");
        _city = Caption("", 708, 152, 204);
        _total = Caption("", 708, 182, 204, 16, "94efcf");
        _pin = ActionButton("固定势力", 742, 220, 136, TogglePin);
        _unpin = ActionButton("解除固定", 742, 220, 136, TogglePin);
        for (int i = 0; i < 30; ++i)
            _names.Add(Caption("", 708 + i % 3 * 68, 266 + i / 3 * 26, 68, 15));
        _previous = ActionButton("上页", 710, 538, 64, () => ShowPage(_pageIndex - 1));
        _page = Caption("", 774, 538, 72);
        _next = ActionButton("下页", 846, 538, 64, () => ShowPage(_pageIndex + 1));
        ActionButton("上一势力", 710, 580, 96, () => StepForce(-1));
        ActionButton("下一势力", 814, 580, 96, () => StepForce(1));

        Caption("种子", 94, 656, 48);
        _seed = new LineEdit { Name = "Seed", Position = new(146, 656), Size = new(202, 32),
            SelectAllOnFocus = true, Alignment = HorizontalAlignment.Center, ContextMenuEnabled = false };
        _seed.AddThemeFontSizeOverride("font_size", 16);
        AddChild(_seed);
        _seed.TextSubmitted += _ => ApplySeed();
        _seed.TextChanged += _ => SeedEdited();
        ActionButton("预览", 354, 656, 72, ApplySeed);
        ActionButton("复制", 432, 656, 72, () =>
        {
            DisplayServer.ClipboardSet(_seed.Text);
            _hint.Text = "已复制种子。复现时请保持剧本、重排设置、新势力和部署地点一致。";
        });
        ActionButton("重新随机", 510, 656, 112, () => UpdatePreview(Options with { Seed = NewSeed() }));
        _summary = Caption("", 92, 695, 544, 16, "ffdf85");
        _confirm = ActionButton("决定", 720, 690, 80, () => Closed(_preview), footer: true, accept: true);
        ActionButton("中止", 808, 690, 80, () => Closed(null), footer: true);
        _hint = Caption("", 0, 734, 1024);
        Refresh();
        if (Options == OpeningShuffle.None) _seed.Text = NewSeed().ToString(CultureInfo.InvariantCulture);
    }

    private static ulong NewSeed() => (ulong)System.Security.Cryptography.RandomNumberGenerator.GetInt32(1, int.MaxValue);

    private void Choice(string title, int x, int width, Func<OpeningShuffle, bool> active,
        Func<OpeningShuffle, OpeningShuffle> change)
    {
        var button = ActionButton(title, x, 44, width, () => ApplySeed(change(Options)));
        button.ToggleMode = true;
        _choices.Add((button, active));
    }

    private void SeedEdited()
    {
        _confirm.Disabled = true;
        _hint.Text = "按回车或点“预览”应用种子。";
    }

    private void ApplySeed() => ApplySeed(Options);
    private void ApplySeed(OpeningShuffle next)
    {
        if (!ulong.TryParse(_seed.Text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong seed))
        {
            HighlightChoices();
            _hint.Text = "种子须为 0 至 18446744073709551615 的整数。";
            _confirm.Disabled = true;
            return;
        }
        UpdatePreview(next with { Seed = seed });
    }

    private void TogglePin()
    {
        var ids = Options.FixedForceIds;
        ApplySeed(Options with { FixedForceIds = ids.Contains(_current) ? ids.Remove(_current) : ids.Add(_current).Sort() });
    }

    private void UpdatePreview(OpeningShuffle options)
    {
        try
        {
            var draft = Draft.WithShuffle(options);
            _selection = draft.Selection();
            _preview = draft;
            Refresh();
        }
        catch (InvalidDataException error)
        {
            HighlightChoices();
            _confirm.Disabled = true;
            _hint.Text = error.Message;
        }
    }

    private void HighlightChoices()
    {
        foreach (var (button, active) in _choices) button.SetPressedNoSignal(active(Options));
    }

    private void Refresh()
    {
        HighlightChoices();
        _seed.Text = Options.Seed.ToString(CultureInfo.InvariantCulture);
        _confirm.Disabled = false;
        _owners.Clear();
        foreach (var f in _selection.Forces)
            foreach (int city in f.CityIds) _owners[city] = f.Id;
        _map.CityColors = _selection.CityColors;
        _map.Selected = _owners.Where(p => Options.FixedForceIds.Contains(p.Value)).Select(p => p.Key).ToHashSet();
        _map.QueueRedraw();
        _summary.Text = Summary(Options);
        if (_summary.Text.Length == 0) _summary.Text = "原始配置";
        bool moved = Draft.Source.Settlements.Any(s => s.OwnerId is int owner && _cities.ContainsKey(s.Id) &&
            (!_owners.TryGetValue(s.Id, out int current) || current != owner));
        _prompt = !Options.Enabled ? "选择“换地”或将替方式即可预览。点击都市查看名单，可先固定想保留的势力。" :
            Options.Territories && !moved ? "本次未能换地。可更换种子、解除固定或单独使用将替。" :
            "国替保留各家城数，空城参与重排。点击都市查看名单，固定后保留原地盘和人员。";
        _hint.Text = _prompt;
        SelectForce(_current);
    }

    private void Hover(int? city)
    {
        if (_confirm.Disabled) return;
        _hint.Text = city is not int id ? _prompt : _owners.TryGetValue(id, out int owner)
            ? $"{_cities[id]}　{_selection.Forces.First(f => f.Id == owner).Name}　点击查看势力" : $"{_cities[id]}　空城";
    }

    private void StepForce(int delta)
    {
        var list = _selection.Forces;
        int index = Array.FindIndex(list, f => f.Id == _current);
        SelectForce(list[(index + delta + list.Length) % list.Length].Id);
    }

    private void SelectForce(int id)
    {
        _current = id;
        _highlight.QueueRedraw();
        var force = _selection.Forces.First(f => f.Id == id);
        bool pinned = Options.FixedForceIds.Contains(id);
        _force.Text = force.Name + (pinned ? "（固定）" : "");
        _pin.Visible = !pinned;
        _pin.Disabled = !_eligible.Contains(id);
        _unpin.Visible = pinned;
        var content = _preview.Compose();
        var people = content.Officers.Where(o => o.State.OwnerId == id && o.State.IsServing)
            .OrderBy(o => o.State.Status).ThenBy(o => o.State.Id).ToArray();
        int? leader = content.Forces.First(f => f.Id == id).LeaderId;
        int home = people.FirstOrDefault(o => o.State.Id == leader)
            ?.State.SettlementId ?? force.CityIds[0];
        _city.Text = $"{_cities.GetValueOrDefault(home, _cities[force.CityIds[0]])}　共 {force.CityIds.Length} 城";
        _total.Text = $"在任 {force.Officers}　士兵 {force.Soldiers}";
        var text = _preview.Composition.Definitions.AddText(_preview.Text);
        _roster = people.Select(o => text.Resolve(o.NameKey)).ToArray();
        ShowPage(0);
    }

    private void DrawCurrentForce()
    {
        foreach (var (city, owner) in _owners)
        {
            if (owner != _current || !Geography.Cities.TryGetValue(city, out var area)) continue;
            var center = new Vector2(area.Center.X, area.Center.Y);
            _highlight.DrawArc(center, 17, 0, Mathf.Tau, 40, Colors.Black, 4, true);
            _highlight.DrawArc(center, 17, 0, Mathf.Tau, 40, Colors.White, 2, true);
        }
    }

    private void ShowPage(int index)
    {
        _pageIndex = index;
        int pages = Math.Max(1, (_roster.Length + _names.Count - 1) / _names.Count);
        _previous.Disabled = index == 0;
        _next.Disabled = index + 1 >= pages;
        _page.Text = $"{index + 1}/{pages}";
        for (int i = 0; i < _names.Count; ++i)
            _names[i].Text = _roster.ElementAtOrDefault(index * _names.Count + i) ?? "";
    }

    private Label Caption(string value, int x, int y, int width, int font = 16, string color = "ffffff")
    {
        var label = new Label { Text = value, Position = new(x, y), Size = new(width, 32), ClipText = true,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(label);
        _text.Apply(label, new(font, new Color(color), GameTextEffect.Outline, Colors.Black));
        return label;
    }

    private InformationActionButton ActionButton(string title, int x, int y, int width, Action action,
        bool footer = false, bool accept = false)
    {
        var button = new InformationActionButton { Textures = Opening.Skin, Title = title, Position = new(x, y),
            Size = new(width, footer ? 48 : 32), MapToggle = !footer, SkinPrefix = accept ? "catalog-accept-" : null,
            TextRole = !footer ? GameButtonTextRole.MapMode : accept ? GameButtonTextRole.ConfirmYes : GameButtonTextRole.ConfirmNo };
        button.Pressed += action;
        AddChild(button);
        return button;
    }

    public override void _Input(InputEvent input)
    {
        if (input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } ||
            input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right })
        { GetViewport().SetInputAsHandled(); Closed(null); }
    }

    public override void _Draw()
    {
        DrawRect(new(0, 0, 1024, 768), new(0, 0, 0, .45f));
        OpeningWindowPainter.Draw(this, Opening.Skin, new(56, 30, 912, 708));
        DrawTexture(Opening.Skin.Get("opening-panel", this), new(88, 92));
        // Cover the stock statistics cells while keeping the panel's outer frame.
        DrawRect(new(706, 123, 212, 496), new Color("091929"));
        DrawRect(new(708, 125, 208, 88), new Color("102b43"));
        DrawLine(new(716, 214), new(908, 214), new Color("99754b"));
        for (int row = 0; row < 10; row += 2)
            DrawRect(new(708, 269 + row * 26, 208, 26), new Color("112a40"));
    }

    public override void _ExitTree() => _text.Dispose();
}
