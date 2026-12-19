using Godot;
using San9.Application.Presentation;
using San9.Content.Interface;
using San9.Content.Text;

namespace San9.Client.Godot;

public partial class PersonnelCommandView : FixedPage
{
    protected override Color PageBackground => new(0, 0, 0, .35f);
    public PersonnelDraft Draft { get; init; } = null!;
    public TextCatalog Texts { get; init; } = null!;
    public TextureService Service { get; init; } = null!;
    public TextureScope Textures { get; init; } = null!;
    public Action Closed { get; init; } = null!;
    public Action Submit { get; init; } = null!;
    public Action ChooseMap { get; init; } = null!;
    public Action SelectionChanged { get; init; } = null!;
    public bool HasChild => _child is not null;
    private Control? _body, _child;
    private PersonnelPresetBar? _presetBar;
    private readonly GameTextPresenter _text = new();
    private int RosterRows => Draft.Kind is "summon" or "move" ? 10 : 5;
    private int RosterTop => Draft.Kind switch { "summon" => 48, "employ" => 216, _ => 88 };
    private Rect2 Bounds
    {
        get
        {
            int width = Draft.Kind switch { "summon" => 592, "move" => 416, "search" => 632, _ => 696 };
            int footer = Draft.Kind == "move" ? 40 : 32;
            int height = RosterTop + OfficerRosterPanel.HeightForRows(RosterRows) + footer;
            return new((Size.X - width) / 2, (Size.Y - height) / 2, width, height);
        }
    }

    public override void _Ready() { Size = new(1024,768); MouseFilter = MouseFilterEnum.Stop; Rebuild(); }
    private void Label(string value, Rect2 bounds) => CommandPanelArt.Label(_body!, _text, value, bounds);
    private OfficerCardData Card(OfficerView person) =>
        new(Texts.Resolve(person.NameKey), $"catalog-person-{person.Id}", person.Abilities);
    private OfficerCardData Card(int id) => Card(Draft.View.Officers.Single(p => p.Id == id));
    private void Person(int? id, Vector2 at)
    {
        _body!.AddChild(new OfficerCard { Service = Service, Textures = Textures, Position = at, Officer = id is int person ? Card(person) : null });
    }
    private void Properties(Vector2 at, params OfficerProperty[] values)
    {
        var properties = new OfficerPropertyList { Textures = Textures, LabelSkinPrefix = "deployment-mode", Position = at };
        properties.SetProperties(values);
        _body!.AddChild(properties);
    }
    public void Rebuild()
    {
        int presetScroll = _presetBar?.ScrollPosition ?? 0;
        _presetBar = null;
        if (_body is not null) { RemoveChild(_body); _body.QueueFree(); }
        _body = new Control { MouseFilter = MouseFilterEnum.Ignore }; AddChild(_body);
        var bounds = Bounds; var at = bounds.Position;
        var window = new CommandWindow { Texts = Texts, Textures = Textures, Title = CommandText.Resolve(Texts, "title." + Draft.Kind), Position = at, Size = bounds.Size,
            CanAccept = Draft.CanExecute, Accepted = Submit, Closed = Closed, Help = () => Notice(Texts.Resolve("ui.command." + Draft.Kind)) };
        _body.AddChild(window);
        var (source, sourceWidth) = CommandPanelArt.SourcePlate(CommandText.Resolve(Texts, "value.source", Draft.PlaceName(Texts, Draft.Home.Id)));
        _body.AddChild(new PersonnelCommandFields { Textures = Textures, Bounds = bounds, Kind = Draft.Kind, SourceWidth = sourceWidth });
        Label(source, new(at, new(sourceWidth,32)));
        if (Draft.Kind != "summon")
        {
            int? days = Draft.Members.IsEmpty ? null : Draft.ArrivalDays(Draft.RepresentativeId!.Value);
            float arrivalX = Draft.Kind is "search" or "employ" ? bounds.Size.X - 8 - 152 : 256;
            _body.AddChild(new CommandArrivalField { Textures = Textures, Position = at + new Vector2(arrivalX,0),
                Size = new(152,32), Text = CommandArrivalField.FormatDays(Texts, days) });
        }
        if (Draft.Kind is "summon" or "move")
        {
            AddPresetBar(bounds, presetScroll);
            AddRelocationRoster(window);
        }
        else if (Draft.Kind == "search")
        {
            window.ActionButton(CommandText.Resolve(Texts, "label.target-region"), "edit", new(0,48,104,40), ChooseMap).Disabled = Draft.Targets.Length < 2;
            Label(Draft.TargetId is int target ? Draft.PlaceName(Texts,target) : "", new(at + new Vector2(104,48), new(128,32)));
            window.ActionButton(CommandText.Resolve(Texts, "label.actor"), "edit", new(0, RosterTop, 104, 40), SelectOfficers).Disabled = Draft.Candidates.IsEmpty;
            AdvisedRoster(at + new Vector2(104, RosterTop));
        }
        else
        {
            window.ActionButton(CommandText.Resolve(Texts, "label.target-officer"), "edit", new(0,48,104,40), SelectRecruit).Disabled = Draft.Targets.Length < 2;
            Person(Draft.TargetId, at + new Vector2(104,48));
            var targetPerson = Draft.View.Officers.SingleOrDefault(p => p.Id == Draft.TargetId);
            Properties(at + new Vector2(312,48),
                new(CommandText.Resolve(Texts, "label.force"), targetPerson?.OwnerId is int owner ? Texts.Resolve(Draft.View.Forces.Single(f => f.Id == owner).NameKey) : targetPerson is null ? "" : "—", 80),
                new(CommandText.Resolve(Texts, "label.loyalty"), targetPerson?.OwnerId is null ? "" : Math.Min(100,Draft.View.World.Officers.Single(p => p.Id == targetPerson.Id).Loyalty).ToString(), 40));
            window.ActionButton(CommandText.Resolve(Texts, "label.actor"), "edit", new(0, RosterTop, 104, 40), SelectOfficers).Disabled = Draft.Candidates.IsEmpty;
            AdvisedRoster(at + new Vector2(104, RosterTop));
        }
        _body.AddChild(new GameMessageBar { Textures = Textures, Text = Draft.Kind == "employ" ? CommandText.Resolve(Texts, "hint.employ") : Texts.Resolve(CommandMenuSkin.HintKey(Draft.Kind)) });
    }

    private void AddPresetBar(Rect2 bounds, int scroll)
    {
        var presets = Draft.PersonnelPresets().ToArray();
        if (presets.Length == 0) return;
        const int width = 136;
        _presetBar = new PersonnelPresetBar
        {
            Position = bounds.Position - new Vector2(width + 72, 36), Size = new(width, bounds.Size.Y + 88),
            Draft = Draft, Presets = presets, Texts = Texts, Textures = Textures, InitialScroll = scroll,
            Toggle = id => { if (Draft.TogglePersonnelPreset(id)) { Rebuild(); SelectionChanged(); } }
        };
        _body!.AddChild(_presetBar);
    }

    private void AddRelocationRoster(CommandWindow window)
    {
        bool summon = Draft.Kind == "summon";
        if (!summon)
        {
            window.ActionButton(CommandText.Resolve(Texts, "label.target-facility"), "edit",
                new(0, 48, 104, 40), ChooseMap).Disabled = Draft.Targets.Length < 2;
            Label(Draft.TargetId is int target ? Draft.DestinationName(Texts, target) : "",
                new(window.Position + new Vector2(104, 48), new(144, 32)));
        }
        window.ActionButton(CommandText.Resolve(Texts, "label.actor"), "edit",
            new(0, RosterTop, 104, 40), SelectOfficers).Disabled = Draft.Candidates.Length < 2;
        var officer = new OfficerRosterColumn(CommandText.Resolve(Texts, "label.officer"), 80);
        var roster = new OfficerRosterPanel
        {
            Service = Service, Textures = Textures, Position = window.Position + new Vector2(104, RosterTop),
            VisibleRows = RosterRows, ShowPagination = true, PaginationSpacing = summon ? 2 : 4,
            PaginationTop = summon ? 4 : 8, PaginationLabelTop = summon ? 10 : 12, CountGap = summon ? 70 : 68,
            Columns = summon ? [officer, new(CommandText.Resolve(Texts, "label.location"), 96),
                new(CommandText.Resolve(Texts, "label.arrival"), 96)] : [officer]
        };
        roster.SetEntries(Draft.Members.Select(id =>
        {
            var person = Draft.View.Officers.Single(p => p.Id == id);
            var card = Card(person);
            return new OfficerRosterEntry(card, summon
                ? [card.Name, Draft.PlaceName(Texts, person.SettlementId!.Value), CommandText.Resolve(Texts, "value.days", Draft.ArrivalDays(id))]
                : [card.Name]);
        }));
        _body!.AddChild(roster);
    }

    private void AdvisedRoster(Vector2 at)
    {
        var roster = new OfficerRosterPanel { Service = Service, Textures = Textures,
            Position = at, ShowPortrait = true, PortraitFollowsPage = false, VisibleRows = RosterRows, ShowPagination = true,
            Columns = Draft.Kind == "employ"
                ? [new(CommandText.Resolve(Texts,"label.advice"),80), new(CommandText.Resolve(Texts,"label.officer"),112),
                    new(CommandText.Resolve(Texts,"label.politics"),64), new(CommandText.Resolve(Texts,"label.arrival"),96)]
                : [new(CommandText.Resolve(Texts,"label.advice"),96), new(CommandText.Resolve(Texts,"label.officer"),128),
                    new(CommandText.Resolve(Texts,"label.politics"),80)] };
        roster.SetEntries(Draft.OrderAdvisedOfficers(Draft.Members).Select(id => new OfficerRosterEntry(Card(id),
            Draft.Kind == "employ"
                ? [Draft.AdviceSymbol(id), Card(id).Name, Card(id).Abilities.Politics.ToString(),
                    Draft.ArrivalDays(id) is int days ? CommandText.Resolve(Texts,"value.days",days) : ""]
                : [Draft.AdviceSymbol(id), Card(id).Name, Card(id).Abilities.Politics.ToString()])));
        _body!.AddChild(roster);
    }
    private void CloseChild()
    { if (_child is not null) { RemoveChild(_child); _child.QueueFree(); _child = null; } Rebuild(); }
    private void Notice(string message)
    {
        var dialog = new GameDialog { Textures = Textures, Size = Size }; dialog.Closed += CloseChild;
        _child = dialog; AddChild(dialog); dialog.SetNotice(message);
    }
    private void SelectOfficers()
    {
        _child = new CatalogView { Title = CommandText.Resolve(Texts, "select.officer"), HintText = Texts.Resolve(CommandMenuSkin.OfficerSelectionHintKey), Service = Service, Textures = Textures,
            CloseTitle = CommandText.Resolve(Texts, "action.cancel"), Pages = PersonnelCatalog.OfficerPages(Draft,Texts), ReadRows = page => PersonnelCatalog.Officers(Draft,Texts,page), Portrait = id => $"catalog-person-{id}",
            InitialCurrentId = Draft.RepresentativeId,
            Selection = new(Draft.Candidates,Draft.Members,Draft.SelectionLimit), CanConfirmSelection = ids => Draft.CanSelect(ids),
            Activated = id => { if (Draft.SetMembers([id])) { CloseChild(); SelectionChanged(); } },
            ConfirmSelection = ids => { if (Draft.SetMembers(ids)) { CloseChild(); SelectionChanged(); } }, Closed = CloseChild };
        AddChild(_child);
    }
    private void SelectRecruit()
    {
        _child = new CatalogView { Title = CommandText.Resolve(Texts, "select.officer"), HintText = CommandText.Resolve(Texts, "hint.employ"), CloseTitle = CommandText.Resolve(Texts, "action.cancel"), Service = Service, Textures = Textures,
            Pages = PersonnelCatalog.OfficerPages(Draft,Texts,targets:true), ReadRows = page => PersonnelCatalog.Officers(Draft,Texts,page,targets:true),
            Portrait = id => $"catalog-person-{id}", InitialCurrentId = Draft.TargetId,
            Activated = id => { if (Draft.SetTarget(id)) { CloseChild(); SelectionChanged(); } }, Closed = CloseChild };
        AddChild(_child);
    }
    public void ShowTargetList(Action showMap, Action cancelled, Action<int> selected)
    {
        if (_child is not null) return;
        Show(); _body!.Hide();
        _child = new CatalogView { Title = Draft.Kind == "search" ? CommandText.Resolve(Texts, "select.region") : CommandText.Resolve(Texts, "select.facility"), Service = Service, Textures = Textures,
            CloseTitle = CommandText.Resolve(Texts, "action.cancel"), HintText = Draft.Kind == "search" ? CommandText.Resolve(Texts, "hint.search-region") : CommandText.Resolve(Texts, "hint.target-facility"),
            Pages = PersonnelCatalog.TargetPages(Draft,Texts), ReadRows = page => PersonnelCatalog.Targets(Draft,Texts,page),
            InitialCurrentId = Draft.TargetId, Activated = id => { CloseChild(); selected(id); }, Closed = () => { CloseChild(); cancelled(); },
            ShowMap = () => { CloseChild(); showMap(); } };
        AddChild(_child);
    }
    public override void _GuiInput(InputEvent input)
    {
        if (_child is null && input is InputEventMouseButton { Pressed:false, ButtonIndex:MouseButton.Right }) Closed();
        AcceptEvent();
    }
    public override void _UnhandledInput(InputEvent input)
    {
        if (_child is not null || !Visible) return;
        if (input is InputEventKey { Pressed:true,Echo:false,Keycode:Key.Escape }) { GetViewport().SetInputAsHandled(); Closed(); }
    }
    public override void _ExitTree() => _text.Dispose();
}

internal partial class PersonnelCommandFields : Control
{
    public TextureScope Textures { get; init; } = null!;
    public Rect2 Bounds { get; init; }
    public string Kind { get; init; } = "";
    public float SourceWidth { get; init; }
    private StyleBoxTexture _field = null!;
    public override void _Ready() { MouseFilter = MouseFilterEnum.Ignore; _field = CommandPanelArt.Field(Textures, this); }
    public override void _Draw()
    {
        var at = Bounds.Position;
        CommandPanelArt.Strip(this,Textures,"deployment-facility",new(at,new(SourceWidth,32)));
        SkinPainter.Tile(this,Textures.Get("deployment-divider", this),new(at+new Vector2(0,40),new(Bounds.Size.X,5)));
        if (Kind is "search" or "move") Field(new(at+new Vector2(104,48),new(Kind == "search" ? 128 : 144,32)));
    }
    private void Field(Rect2 bounds)
    {
        DrawStyleBox(_field,bounds);
        SkinPainter.Tile(this,Textures.Get("deployment-field-rim", this),new(bounds.Position,new(bounds.Size.X,4)));
        SkinPainter.Tile(this,Textures.Get("deployment-field-rim", this),new(bounds.Position+new Vector2(0,bounds.Size.Y-4),new(bounds.Size.X,4)));
    }
    public override void _ExitTree() => _field.Dispose();
}
