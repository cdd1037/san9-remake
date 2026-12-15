using Godot;
using San9.Application.Authoring;
using San9.Application.Presentation;
using San9.Content.Interface;

namespace San9.Client.Godot;

public partial class ScenarioSelectionView : ModalView
{
    public ScenarioSelectionPresentation Definition { get; init; } = null!;
    public OpeningTextures Opening { get; init; } = null!;
    public Action Closed { get; init; } = null!;
    public Action QuitRequested { get; init; } = null!;
    internal Func<string, ScenarioPreparation<OpeningAvailability>> PreviewScenario { get; init; } = null!;
    public Action<ScenarioPreviewEntry, OpeningAvailability> Selected { get; init; } = null!;
    public ScenarioSelectionState State { get; private set; } = null!;
    private ScenarioPreparation<OpeningAvailability>? _preview;
    private bool _selecting;
    public void FocusSelected()
    {
        _rows.GetNode<StartMenuButton>(State.Selected.Id).GrabFocus();
        Prefetch();
    }
    private readonly GameTextPresenter _text = new();
    private readonly Dictionary<string, ScenarioCategoryButton> _categories = [];
    private ScrollContainer _scroll = null!;
    private Control _rows = null!;
    private Label _heading = null!;
    private Label _hint = null!;
    private GameRichTextLabel _description = null!;
    private OpeningMapView _map = null!;
    public override void _Ready()
    {
        Size = new(1024, 768); MouseFilter = MouseFilterEnum.Stop;
        State = new(Definition);
        _map = new OpeningMapView { Name = "PreviewMap", Definition = Definition.Map, Textures = Opening.Art,
            CityColors = State.Selected.CityColors, Preview = Definition.Preview, Position = new(Definition.Preview.Background.X, Definition.Preview.Background.Y) };
        AddChild(_map);
        var panels = new Control { MouseFilter = MouseFilterEnum.Ignore };
        panels.Draw += () =>
        {
            foreach (var sprite in new[] { Definition.DescriptionPanel, Definition.CategoryBar, Definition.PreviewHeading })
                panels.DrawTexture(Opening.Art.Get(sprite.Asset, panels), new(sprite.X, sprite.Y));
        };
        AddChild(panels);
        OpeningPageHeading.Add(this, _text, Definition.Title);
        _heading = AddLabel("", new(548, 108), new(476, 24), 24, new("00f878"));
        _hint = AddLabel(Definition.Prompt, new(0, 736), new(1024, 24), 16, Colors.White, HorizontalAlignment.Center);
        _description = new GameRichTextLabel { Name = "Description", Textures = Opening.Skin,
            Position = new(602, 478), Size = new(400, 164), AutowrapMode = TextServer.AutowrapMode.WordSmart };
        AddChild(_description);
        foreach (var category in Definition.Categories)
        {
            var button = new ScenarioCategoryButton { Name = "Category-" + category.Id, Textures = Opening.Art,
                Highlight = Definition.CategoryHighlight, Title = category.Label,
                Position = new(category.Position.X, category.Position.Y), Size = new(144, 44) };
            button.Pressed += () => ChangeCategory(category.Id);
            button.MouseEntered += () => _hint.Text = category.Hint;
            button.MouseExited += () => _hint.Text = Definition.Prompt;
            _categories.Add(category.Id, button); AddChild(button);
        }
        _scroll = new ScrollContainer { Position = new(0, 180), Size = new(648, 420),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true };
        AddChild(_scroll);
        var back = AddButton(Definition.Back, "Back", Definition.BackLabel, GameButtonTextRole.ConfirmNo);
        back.Pressed += Return;
        AddButton(Opening.Help, "Help");
        AddButton(Opening.Close, "Close").Pressed += QuitRequested;
        BuildRows(); RefreshPreview();
    }
    private Label AddLabel(string text, Vector2 position, Vector2 size, int fontSize, Color color,
        HorizontalAlignment alignment = HorizontalAlignment.Left)
    {
        var label = new Label { Text = text, Position = position, Size = size,
            HorizontalAlignment = alignment, VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore, ClipText = true };
        AddChild(label); _text.Apply(label, new(fontSize, color, GameTextEffect.Outline, Colors.Black));
        return label;
    }
    private StartMenuButton AddButton(StartMenuSprite sprite, string name, string title = "", GameButtonTextRole? textRole = null)
    {
        var image = Opening.Art.Assets[sprite.Asset];
        var button = new StartMenuButton { Name = name, Textures = Opening.Art, Sprite = sprite, Title = title, TextRole = textRole,
            Position = new(sprite.X, sprite.Y), Size = new(image.Width / sprite.Columns, image.Height) };
        AddChild(button); return button;
    }
    private void BuildRows()
    {
        if (_rows is not null) { _scroll.RemoveChild(_rows); _rows.QueueFree(); }
        _rows = new Control { CustomMinimumSize = new(648, State.Entries.Count * 42) };
        _scroll.AddChild(_rows); _scroll.ScrollVertical = 0;
        StartMenuButton? first = null;
        for (int i = 0; i < State.Entries.Count; i++)
        {
            var entry = State.Entries[i];
            // Additional authored scenarios can scroll; the source skin does not limit collection size.
            var sprite = Definition.Rows[Math.Min(i, Definition.Rows.Length - 1)];
            var image = Opening.Art.Assets[sprite.Asset];
            var button = new StartMenuButton { Name = entry.Id, Textures = Opening.Art, Sprite = sprite,
                Title = entry.Title, Position = new(0, i * 42), Size = new(image.Width / sprite.Columns, image.Height) };
            _rows.AddChild(button);
            var year = new Label { Text = CalendarText.Year(entry.Year), Position = new(52, 10), Size = new(48, 16),
                MouseFilter = MouseFilterEnum.Ignore };
            button.AddChild(year); _text.Apply(year, new(16, new Color("f8d860"), GameTextEffect.Outline, new("603000")));
            GameTextMetrics.FitDate(year, 48);
            button.MouseEntered += () => button.GrabFocus();
            button.FocusEntered += () => Preview(entry.Id);
            button.Pressed += () => Select(entry);
            first ??= button;
        }
        first?.GrabFocus();
    }
    private void ChangeCategory(string id)
    {
        if (!State.SelectCategory(id)) return;
        BuildRows(); RefreshPreview();
    }
    private void Preview(string id)
    {
        if (State.Preview(id)) RefreshPreview();
    }
    private void RefreshPreview()
    {
        var entry = State.Selected;
        if (_preview is not null) Prefetch();
        _map.CityColors = entry.CityColors; _map.QueueRedraw();
        _heading.Text = $"{CalendarText.Year(entry.Year)}{entry.Month}月 {entry.Title}";
        _description.Present(entry.Description, GameTextStyles.For(GameTextRole.Message));
        _description.AddThemeConstantOverride("line_separation", GameTextMetrics.LineSpacing(_description.GetThemeFont("normal_font"), 16) + 4);
        foreach (var category in _categories) category.Value.Selected = category.Key == State.CategoryId;
        QueueRedraw();
    }
    private void Prefetch()
    {
        _selecting = false;
        _hint.Text = Definition.Prompt;
        _preview = PreviewScenario(State.Selected.Id);
    }
    private async void Select(ScenarioPreviewEntry entry)
    {
        if (_preview is null || !IsVisibleInTree()) return;
        Preview(entry.Id);
        if (_selecting) return;
        _selecting = true;
        var token = _preview.Token;
        try
        {
            var task = _preview.PrepareAsync();
            await PagePreparation.WaitAsync(task, () => _hint.Text = "正在准备势力数据…", token);
            if (!IsVisibleInTree()) return;
            Selected(entry, await task);
            _preview = null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (token.IsCancellationRequested) return;
            _hint.Text = "剧本数据读取失败，请重新选择剧本重试。";
            GD.PushError($"Failed to preview scenario {entry.Id}: {error}");
        }
        finally { if (!token.IsCancellationRequested) _selecting = false; }
    }
    private void Return()
    {
        _preview = null;
        Closed();
    }
    public override void _Draw()
    {
        void Draw(StartMenuSprite sprite) => DrawTexture(Opening.Art.Get(sprite.Asset, this), new(sprite.X, sprite.Y));
        foreach (var sprite in Definition.Foreground) Draw(sprite);
    }
    public override void _Input(InputEvent input)
    {
        if (!IsVisibleInTree()) return;
        if (input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } ||
            input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right })
        { GetViewport().SetInputAsHandled(); Return(); }
    }
    public override void _ExitTree() => _text.Dispose();
}
