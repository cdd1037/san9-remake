using Godot;
using San9.Application.Authoring;
using San9.Application.Presentation;
using San9.Content.Authoring;
using San9.Content.Interface;
using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Client.Godot;

internal enum OpeningAction { Manual, Random, Cancel, Create }

/// <summary>Startup assignments are transactional; only confirmation publishes to the draft.</summary>
public partial class OpeningSetupDialog : ModalView
{
    public NewGameDraft Draft { get; init; } = null!;
    public OpeningTextures Opening { get; init; } = null!;
    public ForceSelectionPresentation Definition { get; init; } = null!;
    public OpeningMapDefinition Geography { get; init; } = null!;
    public Action QuitRequested { get; init; } = null!;
    internal OpeningAction Mode { get; init; }
    private bool CreateForces => Mode == OpeningAction.Create;
    public Action Closed { get; init; } = null!;
    public Action Changed { get; init; } = null!;
    private readonly GameTextPresenter _text = new();
    private readonly int?[] _rulers = new int?[NewGameSetup.MaximumCreatedForces];
    private readonly int?[] _cities = new int?[NewGameSetup.MaximumCreatedForces];
    private readonly int?[] _colors = new int?[NewGameSetup.MaximumCreatedForces];
    private readonly List<(Label Ruler, Label City, AsyncPortrait Face, StartMenuButton Erase, OpeningColorButton Color)> _slots = [];
    private StartMenuButton _confirm = null!;
    private Label _hint = null!;
    private CatalogView? _list;
    private OpeningCityPicker? _cityPicker;
    private OpeningColorPicker? _colorPicker;
    private GameDialog? _message;
    private readonly HashSet<int> _people = [];
    private Dictionary<int, OfficerDefaults> _officers = null!;

    public override void _Ready()
    {
        Size = new(1024, 768); MouseFilter = MouseFilterEnum.Stop;
        _officers = Draft.Candidates.ToDictionary(p => p.Id);
        if (CreateForces) BuildForces(); else ChoosePeople();
    }
    private void BuildForces()
    {
        for (int i = 0; i < Draft.Setup.Forces.Length; i++)
        {
            var force = Draft.Setup.Forces[i];
            _rulers[i] = force.RulerId;
            _cities[i] = force.CityId;
            _colors[i] = force.ColorCode;
        }
        OpeningPageHeading.Add(this, _text, "创作新势力");
        StartMenuButton? first = null;
        for (int i = 0; i < _rulers.Length; i++)
        {
            int slot = i;
            var layout = Definition.NewForces.Slots[i];
            Label($"新势力 {i + 1}", Point(layout.Label), new(160, 24), 18, new("00f878"));
            var ruler = Button(layout.Ruler, "君主", () => ChooseRuler(slot), hint: "选择担任新势力君主的武将。");
            first ??= ruler;
            Button(layout.City, "都市", () => ChooseCity(slot), hint: "选择新势力的所在都市。");
            var erase = Button(layout.Erase, "消去", () =>
            {
                _rulers[slot] = _cities[slot] = _colors[slot] = null;
                RefreshForces();
            }, hint: "消去这个新势力。");
            var name = Label("", Point(layout.RulerName), new(96, 24), 24, new("f0f0f0"));
            var city = Label("", Point(layout.CityName), new(96, 24), 24, new("f0f0f0"));
            var face = new AsyncPortrait { Service = Opening.Service, View = San9.Content.Images.PortraitView.Face,
                Position = Point(layout.Portrait), Size = new(64, 80), MouseFilter = MouseFilterEnum.Ignore };
            AddChild(face);
            var color = new OpeningColorButton { Name = $"ForceColor{i}", Size = new(24, 24), Visible = false };
            color.Position = face.Position + new Vector2((face.Size.X - color.Size.X) / 2, face.Size.Y + 6);
            color.Pressed += () => ChooseColor(slot);
            color.FocusEntered += () => _hint.Text = "选择势力颜色，也可交由系统自动分配。";
            color.MouseEntered += () => color.GrabFocus();
            AddChild(color);
            _slots.Add((name, city, face, erase, color));
        }
        _confirm = Button(Definition.NewForces.Confirm, "决定", () => Apply(() => Draft.SetForces(CurrentForces())), GameButtonTextRole.ConfirmYes);
        Button(Definition.NewForces.Back, "返回", Closed, GameButtonTextRole.ConfirmNo);
        Button(Opening.Help, "", () => { }); Button(Opening.Close, "", QuitRequested);
        _hint = Label("请创作新势力。", new(0, 736), new(1024, 24));
        _hint.HorizontalAlignment = HorizontalAlignment.Center;
        RefreshForces();
        first!.GrabFocus();
    }
    private void RefreshForces()
    {
        var colors = NewGameComposer.ResolveForceColors(Draft.Source, CurrentForces());
        for (int i = 0; i < _slots.Count; i++)
        {
            var person = _rulers[i] is int id ? _officers[id] : null;
            _slots[i].Ruler.Text = person?.Name ?? "";
            _slots[i].City.Text = _cities[i] is int city ? CityName(city) : "";
            _slots[i].Face.Role = person?.PortraitKey;
            _slots[i].Erase.Disabled = person is null && _cities[i] is null;
            var color = _slots[i].Color;
            if (person is null || !colors.TryGetValue(person.Id, out int code))
            {
                color.Hide();
                continue;
            }
            color.ShowColor(_colors[i], ForceColorEditor.Resolve(Geography, code));
            color.Show();
        }
        bool complete = Enumerable.Range(0, _rulers.Length).All(i => (_rulers[i] is null) == (_cities[i] is null));
        _confirm.Disabled = !complete || CurrentForces().SequenceEqual(Draft.Setup.Forces);
    }
    private IEnumerable<CreatedForce> CurrentForces() => Enumerable.Range(0, _rulers.Length)
        .Where(i => _rulers[i] is not null && _cities[i] is not null)
        .Select(i => new CreatedForce(_rulers[i]!.Value, _cities[i]!.Value, _colors[i]));
    private void ChooseColor(int slot)
    {
        var colors = NewGameComposer.ResolveForceColors(Draft.Source, CurrentForces());
        if (_rulers[slot] is not int ruler || !colors.TryGetValue(ruler, out int current)) return;
        var used = Draft.Source.Forces.Select(f => f.ColorCode)
            .Concat(colors.Where(pair => pair.Key != ruler).Select(pair => pair.Value)).ToHashSet();
        _colorPicker = new OpeningColorPicker { Name = "ColorPicker", Opening = Opening, Geography = Geography,
            Current = current, IsAutomatic = _colors[slot] is null, Used = used, Closed = CloseColorPicker,
            Confirmed = code => { _colors[slot] = code; RefreshForces(); CloseColorPicker(); } };
        AddChild(_colorPicker);
    }
    private void CloseColorPicker() { RemoveChild(_colorPicker!); _colorPicker!.QueueFree(); _colorPicker = null; }
    private void ChooseRuler(int slot)
    {
        var people = _officers.Values.Where(p => NewGameComposer.CanDeploy(p, Draft.Source) && !_rulers.Where((_, i) => i != slot).Contains(p.Id)).ToArray();
        PeopleList("选择武将", people, _rulers[slot] is int id ? [id] : [], 1, ids =>
        {
            _rulers[slot] = _officers[ids.Single()].Id; CloseList(); RefreshForces();
            if (_cities[slot] is null) ChooseCity(slot);
        }, CloseList);
    }
    private void ChooseCity(int slot) => ChooseCity("选择都市", Draft.Compose().Settlements.Where(s =>
        (s.OwnerId is null || Draft.Setup.Forces.Any(f => f.CityId == s.Id)) &&
        !_cities.Where((_, i) => i != slot).Contains(s.Id)), _cities[slot], city =>
        {
            _cities[slot] = city; CloseCityPicker(); RefreshForces();
            if (_rulers[slot] is null) ChooseRuler(slot);
        }, CloseCityPicker);
    private void ChoosePeople()
    {
        var (title, candidates) = Mode switch
        {
            OpeningAction.Manual => ("指定部署新武将", Draft.ManualDeploymentCandidates),
            OpeningAction.Random => ("随机部署新武将", Draft.RandomDeploymentCandidates),
            OpeningAction.Cancel => ("取消部署新武将", Draft.Candidates.Where(p => Draft.Setup.IsDeployed(p.Id))),
            _ => throw new InvalidOperationException()
        };
        var people = candidates.ToArray();
        if (people.Length == 0) { Closed(); return; }
        PeopleList(title, people, _people, people.Length, ids =>
        {
            _people.Clear(); _people.UnionWith(ids); CloseList();
            if (Mode == OpeningAction.Cancel) Apply(() => Draft.CancelDeployment(_people));
            else if (Mode == OpeningAction.Random) Apply(() => Draft.DeployRandomly(_people));
            else ChooseDestination();
        }, Closed);
    }
    private void ChooseDestination() => ChooseCity("选择都市", Draft.Compose().Settlements, null, city =>
    {
        CloseCityPicker();
        int? owner = Draft.Compose().Settlements.Single(s => s.Id == city).OwnerId;
        void Deploy(bool join) => Apply(() => Draft.Deploy(_people, city, join));
        if (owner is null) { Deploy(false); return; }
        _message = new GameDialog { Textures = Opening.Skin, Size = Size };
        _message.SetRichMessage(Definition.JoinForcePrompt);
        _message.Confirmed += () => { CloseMessage(); Deploy(true); };
        _message.Dismissed += () => { CloseMessage(); Deploy(false); };
        AddChild(_message);
    }, () => { CloseCityPicker(); ChoosePeople(); });
    private void PeopleList(string title, OfficerDefaults[] people, IEnumerable<int> selected, int limit,
        Action<IReadOnlySet<int>> confirmed, Action closed)
    {
        bool single = CreateForces;
        var pages = OpeningOfficerCatalog.Pages(Draft.Source, Draft.Text, Mode);
        string hint = Mode switch
        {
            OpeningAction.Create => "选择担任新势力君主的武将。",
            OpeningAction.Manual => "请选择要指定都市的新武将。",
            OpeningAction.Random => "请选择由电脑安排登场地域的新武将。",
            _ => "请选择要取消部署的新武将。"
        };
        _list = new CatalogView { Title = title, HintText = hint,
            Service = Opening.Service, Textures = Opening.Skin, CloseTitle = "中止", TabStripFollowsPage = true,
            TitleBounds = single ? OpeningWindowPainter.TitleBounds : OpeningWindowPainter.DeploymentTitleBounds, MinimumBodyWidth = 588,
            WindowPainter = (canvas, body) => OpeningWindowPainter.Draw(canvas, Opening.Skin, body),
            Pages = pages, ReadRows = page => people.Select(p => new CatalogRow(p.Id,
                pages[page].Columns.Select(c => OpeningOfficerCatalog.Cell(p, c.Id, Draft)).ToArray())).ToArray(),
            Portrait = id => _officers[id].PortraitKey, InitialCurrentId = selected.Cast<int?>().FirstOrDefault(),
            Selection = single ? null : new(people.Select(p => p.Id), selected, limit), ConfirmSelection = confirmed,
            Activated = single ? id => confirmed(new HashSet<int> { id }) : null, Closed = closed };
        AddChild(_list);
    }
    private void ChooseCity(string title, IEnumerable<SettlementInitialState> settlements, int? selected, Action<int> confirmed, Action closed)
    {
        _cityPicker = new OpeningCityPicker { Title = title, Draft = Draft, Geography = Geography, Opening = Opening,
            CreateForceHint = CreateForces,
            Candidates = settlements.Where(s => s.Kind == SettlementKind.City && !s.IsDormant && s.CanHostPersons).Select(s => s.Id).ToArray(),
            InitialCurrentId = selected, Confirmed = confirmed, Closed = closed };
        AddChild(_cityPicker);
    }
    private void CloseCityPicker() { RemoveChild(_cityPicker!); _cityPicker!.QueueFree(); _cityPicker = null; }
    private void CloseList() { RemoveChild(_list!); _list!.QueueFree(); _list = null; }
    private void CloseMessage() { RemoveChild(_message!); _message!.QueueFree(); _message = null; }
    private void Apply(Action action)
    {
        try { action(); }
        catch (InvalidDataException error)
        {
            _message = new GameDialog { Textures = Opening.Skin, Size = Size };
            _message.SetNotice(error.Message);
            _message.Closed += () => { CloseMessage(); if (!CreateForces) ChoosePeople(); };
            AddChild(_message);
            return;
        }
        Changed();
        if (Mode != OpeningAction.Manual) { Closed(); return; }
        _people.Clear();
        ChoosePeople();
    }
    private string CityName(int id) => Draft.Text.Resolve(Draft.Source.Settlements.Single(s => s.Id == id).NameKey);
    private static Vector2 Point(ScenarioPreviewPoint p) => new(p.X, p.Y);
    private Label Label(string title, Vector2 at, Vector2 size, int font = 16, Color? color = null)
    {
        var label = new Label { Text = title, Position = at, Size = size, ClipText = true, VerticalAlignment = VerticalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(label); _text.ApplyAtGlyphCell(label, new(font, color ?? Colors.White, GameTextEffect.Outline, Colors.Black), at); return label;
    }
    private StartMenuButton Button(StartMenuSprite sprite, string title, Action action, GameButtonTextRole? role = null, string? hint = null)
    {
        var image = Opening.Art.Assets[sprite.Asset];
        var button = new StartMenuButton { Textures = Opening.Art, Sprite = sprite, Title = title, TextRole = role,
            TextOffset = new(24, 16), TextSize = new(84, 24), Position = new(sprite.X, sprite.Y), Size = new(image.Width / sprite.Columns, image.Height) };
        button.Pressed += action;
        if (hint is not null)
        {
            button.MouseEntered += () => _hint.Text = hint;
            button.FocusEntered += () => _hint.Text = hint;
        }
        AddChild(button); return button;
    }
    public override void _Input(InputEvent input)
    {
        if (_list is not null || _cityPicker is not null || _colorPicker is not null || _message is not null || !IsVisibleInTree()) return;
        if (input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } || input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right })
        { GetViewport().SetInputAsHandled(); Closed(); }
    }
    public override void _Draw()
    {
        if (!CreateForces) return;
        foreach (var sprite in Definition.NewForces.Foreground.Concat(Definition.NewForces.Slots.Select(s => s.Frame)))
            DrawTexture(Opening.Art.Get(sprite.Asset, this), new(sprite.X, sprite.Y));
    }
    public override void _ExitTree() => _text.Dispose();
}
