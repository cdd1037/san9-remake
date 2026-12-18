using Godot;
using San9.Client.Godot.Settings;
using San9.Content.Interface;

namespace San9.Client.Godot;

internal partial class MediaBrowserView : ModalView
{
    public StartMenuMedia Media { get; init; } = null!;
    public MovieGalleryState? Gallery { get; init; }
    public TextureScope Textures { get; init; } = null!;
    public StartMenuSprite Help { get; init; } = null!;
    public StartMenuSprite Close { get; init; } = null!;
    public Action QuitRequested { get; init; } = null!;
    public StartMenuSprite Back { get; init; } = null!;
    public string BackLabel { get; init; } = "";
    public SceneMusicPlayer Music { get; init; } = null!;
    public string MenuTrack { get; init; } = "";
    public UserSettings Settings { get; init; } = null!;
    public Action Closed { get; set; } = null!;
    private MediaPage Page => Gallery is null ? Media.Music : Media.Gallery;
    private readonly GameTextPresenter _text = new();
    private readonly Dictionary<MediaRow, StartMenuButton> _rows = [];
    private Label _hint = null!;

    public override void _Ready()
    {
        OpeningPageHeading.Add(this, _text, Page.Title);
        _hint = new Label { Name = "Hint", Position = new(0, 736), Size = new(1024, 24), Text = Page.Prompt,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_hint);
        _text.Apply(_hint, GameTextStyles.For(GameTextRole.Message));
        if (Gallery is null) BuildMusic();
        else BuildGallery();
        var back = Button(Back, "Back", BackLabel, textRole: GameButtonTextRole.ConfirmNo);
        back.Pressed += Return;
        back.FocusEntered += RestorePrompt;
        var help = Button(Help, "Help", "");
        help.FocusEntered += RestorePrompt;
        help.Pressed += () => _hint.Text = Gallery is null
            ? "选择曲目循环试听，再次选择可从头播放。按 Esc 或右键返回。"
            : "在剧情中解锁影片。按 PgUp、PgDn 翻页，选择影片回放，按 Esc 或右键返回。";
        Button(Close, "Close", "").Pressed += QuitRequested;
    }

    public void FocusSelection()
    {
        if (Gallery is null) _rows[Page.Rows[0]].GrabFocus();
        else if (Gallery.Selected is { } selected) _rows[selected].GrabFocus();
        else _tabs[Gallery.Page].GrabFocus();
    }

    private StartMenuButton Button(StartMenuSprite sprite, string name, string title, Vector2 offset = default,
        GameButtonTextRole? textRole = null, bool disabled = false, float inset = 0)
    {
        var image = Textures.Assets[sprite.Asset];
        var button = new StartMenuButton
        {
            Name = name, Textures = Textures, Sprite = sprite, Title = title, TextRole = textRole,
            Position = new(sprite.X, sprite.Y), Size = new(image.Width / sprite.Columns, image.Height),
            TextOffset = offset, TextSize = new(256, 24), HitInsetY = inset,
            TextStyle = textRole is null ? RowStyle : null,
            Disabled = disabled, FocusMode = disabled ? FocusModeEnum.None : FocusModeEnum.All
        };
        AddChild(button);
        return button;
    }

    private static GameTextStyle RowStyle(bool active, bool pressed, bool disabled) =>
        new(24, new Color(active || pressed ? "f8d860" : "f0f0f0"), GameTextEffect.Outline,
            new Color(active || pressed ? "603000" : "000000"));

    private void RestorePrompt() => _hint.Text = Page.Prompt;

    public override void _Draw()
    {
        void Paint(StartMenuSprite sprite) => DrawTexture(Textures.Get(sprite.Asset, this), new(sprite.X, sprite.Y));
        foreach (var sprite in Page.Background) Paint(sprite);
        if (Gallery?.Selected?.Preview is { } preview) Paint(preview);
        foreach (var sprite in Page.Foreground) Paint(sprite);
    }

    private bool _wasEnabled;
    private Sprite2D? _marker;
    private StartMenuButton? _playingTrack;
    private double _elapsed;

    private void BuildMusic()
    {
        _wasEnabled = Music.Enabled;
        Music.SetMapTrack(null);
        Music.SetEnabled(true);
        int number = 0;
        foreach (var row in Page.Rows)
        {
            string title = $"{++number,2} {row.Title}";
            var button = Button(row.Button, $"Track{number}", title,
                new(row.Button.X == 0 ? 18 : 252, 19), inset: 11);
            button.MouseEntered += () => _hint.Text = Page.Hint;
            button.FocusEntered += () => _hint.Text = Page.Hint;
            button.MouseExited += RestorePrompt;
            button.Pressed += () => PlayTrack(row);
            _rows.Add(row, button);
        }
        Button(Media.EmptyTrack, "EmptyTrack", "", disabled: true).MouseFilter = MouseFilterEnum.Ignore;
        _marker = new Sprite2D { Name = "Playing", Texture = Textures.Get(Media.Marker.Asset, this),
            Hframes = Media.Marker.Columns, Centered = false, Visible = false };
        AddChild(_marker);
    }

    private void PlayTrack(MediaRow row)
    {
        _marker!.Hide();
        if (_playingTrack is not null) _playingTrack.ShowTitle(_playingTrack.Title);
        _playingTrack = null;
        try
        {
            if (!Music.RestartPreview(row.Role)) { _hint.Text = "未安装这首曲子。"; return; }
            _hint.Text = Page.Hint;
            _playingTrack = _rows[row];
            _playingTrack.ShowTitle("   " + row.Title);
            _marker.Position = new(row.Button.X == 0 ? Media.Marker.X : 762, row.Button.Y + Media.Marker.Y);
            _elapsed = 0;
            _marker.Frame = 0;
            _marker.Show();
        }
        catch (Exception error)
        {
            Music.SetMapTrack(null);
            _hint.Text = "无法播放这首曲子。";
            GD.PushWarning(error.ToString());
        }
    }

    public override void _Process(double delta)
    {
        if (_marker is not { Visible: true }) return;
        _elapsed += delta;
        _marker.Frame = (int)(_elapsed / .25 % _marker.Hframes);
    }

    private void Return()
    {
        if (_playing) return;
        if (Gallery is null)
        {
            Music.SetMapTrack(null);
            Music.SetEnabled(_wasEnabled);
            Music.SetMapTrack(MenuTrack);
        }
        Closed();
    }

    public override void _Input(InputEvent input)
    {
        if (!IsVisibleInTree()) return;
        if (_playing) { GetViewport().SetInputAsHandled(); return; }
        if (input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } ||
            input is InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Right })
        {
            GetViewport().SetInputAsHandled();
            Return();
        }
        else if (Gallery is not null && input is InputEventKey { Pressed: true, Keycode: Key.Pageup or Key.Pagedown } key)
        {
            GetViewport().SetInputAsHandled();
            ChangePage(Math.Clamp(Gallery.Page + (key.Keycode == Key.Pageup ? -1 : 1), 0, _tabs.Count - 1));
        }
    }

    public override void _ExitTree()
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
        Textures.Dispose();
        _text.Dispose();
    }
}
