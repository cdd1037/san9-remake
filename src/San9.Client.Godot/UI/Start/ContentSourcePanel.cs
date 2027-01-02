using Godot;

namespace San9.Client.Godot;

/// <summary>Select a read-only installation or retry the configured package.</summary>
public partial class ContentSourcePanel : Control
{
    public string ContentRoot { get; init; } = "";
    public string Failure { get; init; } = "";
    public bool AllowOriginal { get; init; }
    internal Func<OriginalLocation?, CancellationToken, Task> Continue { get; init; } = null!;
    private readonly CancellationTokenSource _lifetime = new();
    private CenterContainer _center = null!;
    private PanelContainer _card = null!;
    private Label _status = null!;
    private LineEdit _source = null!;
    private CheckBox _textEdits = null!;
    private Button _start = null!;
    private bool _busy;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        Theme = ContentEditorStyle.Create(GetThemeFont("font"));
        var background = new ColorRect { Color = new("111820"), MouseFilter = MouseFilterEnum.Ignore };
        AddChild(background); background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var margin = new MarginContainer();
        AddChild(margin); margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        foreach (string edge in new[] { "left", "top", "right", "bottom" }) margin.AddThemeConstantOverride("margin_" + edge, 24);
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        margin.AddChild(scroll);
        _center = new CenterContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        scroll.AddChild(_center);
        _card = new PanelContainer();
        var surface = new StyleBoxFlat { BgColor = new("1b222c"), BorderColor = new("394758"),
            ContentMarginLeft = 24, ContentMarginRight = 24, ContentMarginTop = 22, ContentMarginBottom = 22 };
        surface.SetCornerRadiusAll(12); surface.SetBorderWidthAll(1);
        _card.AddThemeStyleboxOverride("panel", surface);
        _center.AddChild(_card);
        var layout = new VBoxContainer();
        layout.AddThemeConstantOverride("separation", 12);
        _card.AddChild(layout);
        layout.AddChild(Text("选择游戏内容", 26, ContentEditorStyle.Accent));
        if (AllowOriginal)
        {
            layout.AddChild(Text("选择繁中 PK 1.0.1.0 脱壳版或 Steam 版的安装目录。游戏直接读取原版文件，不会修改原版或复制资源。"));
            var row = Row(layout);
            _source = PathField("", "选择含 San9PK.exe 或 San9WPK.exe 的目录");
            row.AddChild(_source);
            row.AddChild(Action("选择目录", SelectSource));
            _textEdits = new CheckBox { Text = "应用原版文本修订", ButtonPressed = true,
                TooltipText = "仅对已核对的原版文本生效。模组改过文本时自动使用通用繁简转换。" };
            layout.AddChild(_textEdits);
            _start = Action("进入游戏", async () => await Enter(new(_source.Text, _textEdits.ButtonPressed)));
            CompanionPanelStyle.Primary(_start);
            _start.Disabled = true;
            layout.AddChild(_start);
        }
        layout.AddChild(Text("已有内容包", 14, ContentEditorStyle.Muted));
        var package = Row(layout);
        package.AddChild(PathField(ContentRoot));
        package.AddChild(Action("重新加载内容包", async () => await Enter(null)));
        _status = Text(Failure, 14, new Color("edb79a"));
        layout.AddChild(_status);
        Resized += FitCard;
        FitCard();
    }

    private void FitCard()
    {
        _card.CustomMinimumSize = new(Math.Clamp(Size.X - 64, 360, 880), 0);
        _center.CustomMinimumSize = new(0, Math.Max(0, Size.Y - 48));
    }

    private static Label Text(string text, int size = 16, Color? color = null)
    {
        var label = new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        label.AddThemeFontSizeOverride("font_size", size);
        if (color is { } value) label.AddThemeColorOverride("font_color", value);
        return label;
    }

    private static HBoxContainer Row(Control parent)
    {
        var row = new HBoxContainer(); row.AddThemeConstantOverride("separation", 10); parent.AddChild(row); return row;
    }

    private static LineEdit PathField(string path, string placeholder = "") => new()
    {
        Text = path, PlaceholderText = placeholder, Editable = false, TooltipText = path,
        SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new(0, 38)
    };

    private static Button Action(string text, System.Action pressed)
    {
        var button = new Button { Text = text, CustomMinimumSize = new(0, 38) };
        button.Pressed += () => pressed(); return button;
    }

    private void SelectSource()
    {
        if (_busy) return;
        var dialog = new FileDialog { Title = "选择原版游戏目录", Access = FileDialog.AccessEnum.Filesystem,
            FileMode = FileDialog.FileModeEnum.OpenDir, UseNativeDialog = true };
        dialog.DirSelected += path =>
        {
            _source.Text = _source.TooltipText = path;
            _start.Disabled = false;
            _status.Text = "";
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree;
        AddChild(dialog);
        dialog.PopupCentered(new(800, 560));
    }

    private async Task Enter(OriginalLocation? location)
    {
        if (_busy || _lifetime.IsCancellationRequested) return;
        _busy = true;
        Hide();
        try
        {
            await Continue(location, _lifetime.Token);
            if (!_lifetime.IsCancellationRequested) QueueFree();
        }
        catch (Exception error)
        {
            if (_lifetime.IsCancellationRequested) return;
            _status.Text = error.Message;
            _busy = false;
            Show();
        }
    }

    public override void _ExitTree()
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
