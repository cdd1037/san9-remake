using Godot;
using San9.Application.Authoring;
using San9.Content.Authoring;
using San9.Application.Presentation;
using San9.Content.Interface;
using San9.Content.Packages;

namespace San9.Client.Godot;

/// <summary>Owns opening drafts and delegates confirmed game creation to the host.</summary>
public partial class StartMenuView : FixedPage, IModalInputRouter
{
    protected override Color PageBackground => Colors.Black;
    public StartMenuPresentation Definition { get; init; } = null!;
    public ScenarioSelectionPresentation SelectionDefinition { get; set; } = null!;
    private OpeningPreparation? _scenarios;
    public Persistence.ClientDataPaths DataPaths { get; init; } = null!;
    public Func<string, int[], San9.Core.Domain.NewGameSettings, int, NewGameSetup, Task> BeginGame { get; init; } = null!;
    public TextureService Service { get; init; } = null!;
    public Settings.UiPreferencesSession Preferences { get; init; } = new();
    public string ContentRoot { get; init; } = "";
    private SharedDataEditor? _sharedDataEditor;
    private PortraitEditor? _portraitEditor;
    private ScenarioEditor? _scenarioEditor;
    private MapEditor? _mapEditor;
    private FontSettingsView? _fontSettings;
    private TextureScope _textures = null!;
    private StartMenuArtwork _artwork = null!;
    private Label _hint = null!;
    private Control _controls = null!;
    private ScenarioSelectionView? _selection;
    private ForceSelectionView? _forces;
    private OpeningSettingsView? _settings;
    private GameDialog? _quit;
    private TextureScope _menuSkin = null!;
    private Control? _returnPage, _returnFocus;
    private readonly GameTextPresenter _text = new();
    private OpeningTextures _opening = null!;
    private CancellationTokenSource? _pendingPage;

    public async Task PrepareAsync(CancellationToken token)
    {
        await Task.WhenAll(_textures.WaitUntilReadyAsync(token), _menuSkin.WaitUntilReadyAsync(token));
        token.ThrowIfCancellationRequested();
        _opening = new(Service, SelectionDefinition, Definition);
    }
    public void FocusDefault() => _controls.GetNode<StartMenuButton>("new-game").GrabFocus();

    public override void _Ready()
    {
        ModalStack.Attach(this);
        MouseFilter = MouseFilterEnum.Stop;
        _textures = Service.CreateImageScope();
        _textures.Request(Definition.Assets);
        _menuSkin = Service.CreateScope(Service.Roles);
        _menuSkin.RequestPrefixes("dialog-");
        _artwork = new StartMenuArtwork { Definition = Definition, Textures = _textures, Size = Size,
            MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_artwork);
        _controls = new Control { Name = "OpeningControls", Size = Size, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_controls);
        _hint = new Label { Position = new(0, 736), Size = new(1024, 24), Text = Definition.Prompt,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore };
        _controls.AddChild(_hint);
        _text.Apply(_hint, GameTextStyles.For(GameTextRole.Message));
        LoadGallery();
        foreach (var entry in Definition.Entries)
        {
            var button = AddButton(entry.Button, entry.Label);
            button.Name = entry.Id;
            if (entry.Id == "new-game") button.Pressed += OpenScenarioSelection;
            if (entry.Id == "load-game") button.Pressed += OpenLoad;
            if (entry.Id == "create-officer") button.Pressed += OpenOfficerEditor;
            if (entry.Id is "music" or "gallery")
            {
                bool gallery = entry.Id == "gallery";
                button.Disabled = Definition.Media is null || gallery && _gallery?.Available != true;
                if (button.Disabled) button.FocusMode = FocusModeEnum.None;
                else button.Pressed += () => OpenMedia(gallery);
            }
            if (entry.Id == "exit") button.Pressed += RequestQuit;
            button.MouseEntered += () => Select(entry);
            button.FocusEntered += () => Select(entry);
            button.MouseExited += RestorePrompt;
        }
        AddButton(Definition.Help, "").MouseEntered += RestorePrompt;
        var close = AddButton(Definition.Close, "");
        close.Name = "Close"; close.MouseEntered += RestorePrompt; close.Pressed += RequestQuit;
        AddNoticeButton(new(Size.X - 72, 572));
        AddEditorButton("OpenSharedDataEditor", "编辑游戏资料", "game-data-editor.svg", new(32, 560), OpenSharedDataEditor);
        AddEditorButton("OpenPortraitEditor", "编辑头像", "portrait-editor.svg", new(120, 560), OpenPortraitEditor);
        AddEditorButton("OpenScenarioEditor", "编辑剧本", "scenario-editor.svg", new(208, 560), OpenScenarioEditor);
        AddEditorButton("OpenMapEditor", "编辑地图", "map-editor.svg", new(296, 560), OpenMapEditor);
        AddEditorButton("OpenFontSettings", "字体设置", "font-settings.svg", new(384, 560), OpenFontSettings);
        AddEditorButton("OpenMods", $"模组管理 · 当前方案 {DataPaths.Mods?.Plan.Profile ?? "default"}",
            "mods.svg", new(472, 560), OpenMods);
        RestorePrompt();
    }

    private void AddNoticeButton(Vector2 position)
    {
        var button = AddIconButton("OpenNotices", "查看游戏公告和更新说明。", "notices.svg", position, 56, 0);
        var hover = new StyleBoxFlat
        {
            DrawCenter = false, BorderColor = new("ffe095"),
            ShadowColor = new("ffb13880"), ShadowSize = 5,
            ContentMarginLeft = 0, ContentMarginRight = 0, ContentMarginTop = 0, ContentMarginBottom = 0,
            ExpandMarginLeft = 2, ExpandMarginRight = 2, ExpandMarginTop = 2, ExpandMarginBottom = 2
        };
        hover.SetBorderWidthAll(2);
        hover.SetCornerRadiusAll(30);
        button.AddThemeStyleboxOverride("hover", hover);
        var dot = NoticeHistoryView.UnreadDot(new(48, 8));
        button.AddChild(dot);
        void Refresh()
        {
            dot.Visible = StartupNotice.Active.Any(notice => !notice.IsAcknowledged(DataPaths));
            button.TooltipText = button.AccessibilityName = dot.Visible ? "公告，有未读消息" : "公告";
        }
        button.Pressed += () => AddChild(new NoticeHistoryView
            { Name = "NoticeHistory", DataPaths = DataPaths, Read = Refresh });
        Refresh();
    }

    private void OpenMods()
    {
        _controls.Hide();
        var manager = new ModManagerView { Name = "ModManager", DataPaths = DataPaths,
            BaseRoot = DataPaths.Mods?.BaseContentRoot ?? ContentRoot };
        manager.Closed = () =>
        {
            manager.Hide();
            manager.QueueFree();
            _controls.Show();
            _controls.GetNode<Button>("OpenMods").GrabFocus();
        };
        AddChild(manager);
    }

    private void OpenFontSettings()
    {
        if (_fontSettings is not null) return;
        _controls.Hide();
        _fontSettings = new FontSettingsView { Name = "FontSettings", Service = Service, Preferences = Preferences, Closed = () =>
        {
            _fontSettings!.QueueFree(); _fontSettings = null; _controls.Show();
            _controls.GetNode<Button>("OpenFontSettings").GrabFocus();
        } };
        AddChild(_fontSettings);
    }

    private void AddEditorButton(string name, string title, string icon, Vector2 position, Action open) =>
        AddIconButton(name, title, icon, position, 64, 8).Pressed += open;

    private Button AddIconButton(string name, string title, string icon, Vector2 position, int width, int padding)
    {
        var button = new Button
        {
            Name = name, AccessibilityName = title,
            Icon = GD.Load<Texture2D>("res://assets/icons/" + icon),
            IconAlignment = HorizontalAlignment.Center, ExpandIcon = true,
            Position = position, Size = Vector2.One * (width + 2 * padding),
            TextureFilter = TextureFilterEnum.LinearWithMipmaps
        };
        button.AddThemeConstantOverride("icon_max_width", width);
        var style = new StyleBoxEmpty
        { ContentMarginLeft = padding, ContentMarginRight = padding, ContentMarginTop = padding, ContentMarginBottom = padding };
        foreach (string state in new[] { "normal", "hover", "pressed", "hover_pressed", "disabled", "focus" })
            button.AddThemeStyleboxOverride(state, style);
        button.AddThemeColorOverride("icon_normal_color", new(0.85f, 0.85f, 0.85f));
        button.AddThemeColorOverride("icon_hover_color", Colors.White);
        button.AddThemeColorOverride("icon_focus_color", Colors.White);
        button.AddThemeColorOverride("icon_pressed_color", new(0.65f, 0.65f, 0.65f));
        button.AddThemeColorOverride("icon_hover_pressed_color", new(0.65f, 0.65f, 0.65f));
        void ShowHint() => _hint.Text = title;
        button.MouseEntered += ShowHint;
        button.FocusEntered += ShowHint;
        button.MouseExited += RestorePrompt;
        button.FocusExited += RestorePrompt;
        _controls.AddChild(button);
        return button;
    }
    private StartMenuButton AddButton(StartMenuSprite sprite, string title)
    {
        var image = Service.ImageAssets[sprite.Asset];
        var button = new StartMenuButton { Textures = _textures, Sprite = sprite, Title = title,
            Position = new(sprite.X, sprite.Y), Size = new(image.Width / sprite.Columns, image.Height) };
        _controls.AddChild(button);
        return button;
    }
    private void OpenOfficerEditor() => OpenSharedDataEditor(true);
    private void OpenSharedDataEditor() => OpenSharedDataEditor(false);
    private void OpenSharedDataEditor(bool officers)
    {
        if (_sharedDataEditor is not null) return;
        _controls.Hide();
        _sharedDataEditor = new SharedDataEditor { DataPaths = DataPaths, Preferences = Preferences, OpenOfficers = officers, Name = "SharedDataEditor", ContentRoot = ContentRoot, Service = Service, Closed = () =>
        {
            _sharedDataEditor!.QueueFree(); _sharedDataEditor = null; _controls.Show();
            if (officers) _controls.GetNode<StartMenuButton>("create-officer").GrabFocus();
            else _controls.GetNode<Button>("OpenSharedDataEditor").GrabFocus();
        } };
        AddChild(_sharedDataEditor);
    }
    private void OpenPortraitEditor()
    {
        if (_portraitEditor is not null) return;
        _controls.Hide();
        _portraitEditor = new PortraitEditor { Name = "PortraitEditor",
            Player = DataPaths.ForContent(ContentRoot),
            Service = Service, Closed = () =>
            {
                _portraitEditor!.QueueFree(); _portraitEditor = null; _controls.Show();
                _controls.GetNode<Button>("OpenPortraitEditor").GrabFocus();
            } };
        AddChild(_portraitEditor);
    }
    private void OpenScenarioEditor()
    {
        if (_scenarioEditor is not null) return;
        _controls.Hide();
        _scenarioEditor = new ScenarioEditor { Player = DataPaths.ForContent(ContentRoot), Name = "ScenarioEditor",
            Geography = SelectionDefinition.Map, MapService = Service,
            CategoryLabels = SelectionDefinition.Categories.ToDictionary(c => c.Id, c => c.Label), Published = entries =>
        {
            SelectionDefinition = SelectionDefinition.WithEntries(entries);
            _selection?.QueueFree(); _selection = null;
        }, Closed = () =>
        {
            _scenarioEditor!.QueueFree(); _scenarioEditor = null; _controls.Show();
            _controls.GetNode<Button>("OpenScenarioEditor").GrabFocus();
        } };
        AddChild(_scenarioEditor);
    }
    private void OpenMapEditor()
    {
        if (_mapEditor is not null) return;
        _controls.Hide();
        _mapEditor = new MapEditor { Player = DataPaths.ForContent(ContentRoot), Name = "MapEditor", Closed = () =>
        {
            _mapEditor!.QueueFree(); _mapEditor = null; _controls.Show();
            _selection?.QueueFree(); _selection = null;
            _controls.GetNode<Button>("OpenMapEditor").GrabFocus();
        } };
        AddChild(_mapEditor);
    }
    private async void OpenPage(Func<CancellationToken, Task> prepare, Action show, Action? cleanup = null)
    {
        if (_pendingPage is not null || _loading || !_controls.IsVisibleInTree()) return;
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _pendingPage = pending;
        try
        {
            await PagePreparation.WaitAsync(prepare(pending.Token),
                () => _hint.Text = "正在准备…（右键或 Esc 取消）", pending.Token);
            pending.Token.ThrowIfCancellationRequested();
            show();
            _controls.Hide();
            _artwork.MenuVisible = false;
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested)
        {
            if (!_lifetime.IsCancellationRequested) RestorePrompt();
        }
        catch (Exception error)
        {
            if (!pending.IsCancellationRequested) _hint.Text = "无法打开页面：" + error.Message;
            GD.PushWarning(error.ToString());
        }
        finally { _pendingPage = null; cleanup?.Invoke(); }
    }
    private void OpenScenarioSelection() => OpenPage(PrepareScenarios, ShowScenarioSelection);
    private async Task PrepareScenarios(CancellationToken token)
    {
        var player = DataPaths.ForContent(ContentRoot);
        var selection = SelectionDefinition;
        if (_selection is null)
        {
            var definition = SelectionDefinition;
            var warnings = new List<string>();
            try { selection = await Task.Run(() => ContentCatalogFiles.LoadSelectionAsync(player, definition, warnings.Add, token), token); }
            finally { foreach (string message in warnings) GD.PushWarning(message); }
            token.ThrowIfCancellationRequested();
            if (warnings.Count > 0)
                selection = selection with { Prompt = $"已跳过 {warnings.Count} 个异常剧本，可在模组管理中执行完整检查。" };
        }
        var scenarios = new OpeningPreparation(player);
        try
        {
            var state = _selection?.State ?? new ScenarioSelectionState(selection);
            scenarios.Preview(state.Selected.Id);
            await _opening.WaitUntilReadyAsync(token);
            token.ThrowIfCancellationRequested();
            _scenarios = scenarios;
            if (_selection is null)
            {
                _selection = new ScenarioSelectionView { Name = "ScenarioSelection", Definition = selection,
                    Opening = _opening, Closed = ReturnToMenu, QuitRequested = RequestQuit, Selected = OpenForces,
                    PreviewScenario = id => _scenarios!.Preview(id) };
                AddChild(_selection);
            }
        }
        catch
        {
            scenarios.Dispose();
            throw;
        }
    }
    private void ShowScenarioSelection()
    {
        _selection!.Show(); _selection.FocusSelected();
    }
    private void OpenForces(ScenarioPreviewEntry entry, OpeningAvailability availability)
    {
        if (_forces is not null) return;
        _selection!.Hide();
        _forces = new ForceSelectionView { Name = "ForceSelection", Definition = SelectionDefinition, Entry = entry,
            LoadScenario = token => _scenarios!.LoadDraftAsync(entry.Id, token), Availability = availability,
            Opening = _opening, QuitRequested = RequestQuit,
            Confirmed = OpenSettings, Closed = () =>
            {
                _settings?.QueueFree(); _settings = null;
                _forces!.QueueFree(); _forces = null; ShowScenarioSelection();
            } };
        AddChild(_forces);
    }
    private void OpenSettings()
    {
        if (_settings is null)
        {
            _settings = new OpeningSettingsView { Name = "OpeningSettings", Definition = SelectionDefinition,
                Opening = _opening, QuitRequested = RequestQuit,
                Confirmed = (settings, damage) => BeginGame(_forces!.Entry.Id, _forces.Selected.ToArray(), settings, damage, _forces.Setup),
                Closed = () =>
                {
                    _settings!.Hide(); _forces!.Show(); _forces.GetNode<StartMenuButton>("Confirm").GrabFocus();
                } };
            AddChild(_settings);
        }
        _forces!.Hide(); _settings.Show(); _settings.FocusDefault();
    }
    private void ReturnToMenu()
    {
        _scenarios?.Dispose(); _scenarios = null;
        _selection!.Hide(); _artwork.MenuVisible = true; _controls.Show();
        _controls.GetNode<StartMenuButton>("new-game").GrabFocus(); RestorePrompt();
    }
    private void RequestQuit()
    {
        if (_quit is not null) return;
        _returnFocus = GetViewport().GuiGetFocusOwner();
        _returnPage = _mediaBrowser is not null ? _mediaBrowser :
            _settings is { Visible: true } ? _settings : _forces is { Visible: true } ? _forces :
            _selection is { Visible: true } ? _selection : _controls;
        _returnPage.Hide();
        _artwork.MenuVisible = true; _artwork.IllustrationVisible = false;
        _quit = new GameDialog { Name = "QuitConfirmation", Textures = _menuSkin, Size = Size, PreferredWidth = 288 };
        _quit.SetRichMessage(Definition.QuitPrompt);
        _quit.Confirmed += () => GetTree().Quit();
        _quit.Dismissed += CancelQuit;
        AddChild(_quit); _quit.FocusDefaultButton();
    }
    private void CancelQuit()
    {
        if (_quit is null) return;
        RemoveChild(_quit); _quit.QueueFree(); _quit = null;
        _artwork.IllustrationVisible = true;
        _artwork.MenuVisible = _returnPage == _controls;
        _returnPage!.Show();
        if (IsInstanceValid(_returnFocus)) _returnFocus!.GrabFocus();
        _returnPage = null; _returnFocus = null;
    }
    public override void _Input(InputEvent input)
    {
        bool back = input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } ||
            input is InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Right };
        if (_pendingPage is not null || _loading)
        {
            GetViewport().SetInputAsHandled();
            if (back) _pendingPage?.Cancel();
            return;
        }
        if (!back || (_loadView is null && _quit is null)) return;
        GetViewport().SetInputAsHandled();
        if (_loadView is not null) _loadView.Back();
        else CancelQuit();
    }
    public override void _UnhandledInput(InputEvent input)
    {
        if (!IsVisibleInTree() || _quit is not null || !_controls.Visible) return;
        if (input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } ||
            input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right })
        { GetViewport().SetInputAsHandled(); RequestQuit(); }
    }
    private void Select(StartMenuEntry entry)
    {
        _artwork.Select(entry);
        _hint.Text = entry.Id switch
        {
            "gallery" or "music" when Definition.Media is null => "请更新开局内容包。",
            "gallery" when _gallery?.Available != true => _profileNotice ?? Definition.Media!.LockedHint,
            _ => entry.Hint
        };
    }
    private void RestorePrompt() => _hint.Text = _profileNotice ?? Definition.Prompt;
    public override void _ExitTree()
    {
        _scenarios?.Dispose();
        _lifetime.Cancel(); _lifetime.Dispose();
        _opening?.Dispose(); _textures.Dispose(); _menuSkin.Dispose(); _text.Dispose();
    }
}
