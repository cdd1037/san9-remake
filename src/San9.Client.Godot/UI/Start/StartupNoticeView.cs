using Godot;

namespace San9.Client.Godot;

internal partial class StartupNoticeView : FixedPage
{
    private readonly TaskCompletionSource _confirmed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Label _title = new();
    public StartupNotice Notice { get; init; } = null!;
    public bool Reviewing { get; init; }
    public string? SaveRoot { get; init; }
    public Task Confirmed => _confirmed.Task;
    protected override Color PageBackground => new("0b141d");

    public override void _Ready()
    {
        _title.Text = Notice.Title;
        _title.Position = new(128, 65);
        _title.Size = new(768, 60);
        _title.HorizontalAlignment = HorizontalAlignment.Center;
        _title.VerticalAlignment = VerticalAlignment.Center;
        _title.AddThemeFontSizeOverride("font_size", 38);
        _title.AddThemeColorOverride("font_color", new("ffe1a3"));
        AddChild(_title);

        var body = new RichTextLabel
        {
            BbcodeEnabled = true, Position = new(106, 144), Size = new(812, 488),
            SelectionEnabled = true, Text = Notice.Body
        };
        body.AddThemeColorOverride("default_color", new("e5e8e8"));
        body.AddThemeFontSizeOverride("normal_font_size", 20);
        body.AddThemeConstantOverride("line_separation", 5);
        body.MetaClicked += OpenLink;
        AddChild(body);

        var confirm = ActionButton(Reviewing ? "关闭" : "我已知晓，继续", new(392, 645));
        confirm.Pressed += () =>
        {
            if (Reviewing) QueueFree();
            else _confirmed.TrySetResult();
        };
        AddChild(confirm);
        confirm.GrabFocus();
    }

    public override void _Input(InputEvent input)
    {
        if (!Reviewing || !NoticeHistoryView.IsBack(input)) return;
        GetViewport().SetInputAsHandled();
        QueueFree();
    }

    internal static Button ActionButton(string title, Vector2 position)
    {
        var confirm = new Button { Text = title, Position = position, Size = new(240, 50) };
        confirm.AddThemeFontSizeOverride("font_size", 22);
        foreach (string state in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_focus_color" })
            confirm.AddThemeColorOverride(state, new("292019"));
        foreach (var (state, fill) in new[] { ("normal", "e6bf82"), ("hover", "ffdc99"), ("pressed", "c89c60") })
            confirm.AddThemeStyleboxOverride(state, ContentEditorStyle.Surface(fill, "ffe2a8"));
        var focus = ContentEditorStyle.Surface("00000000", "f6cf8c");
        focus.ExpandMarginLeft = focus.ExpandMarginRight = focus.ExpandMarginTop = focus.ExpandMarginBottom = 4;
        confirm.AddThemeStyleboxOverride("focus", focus);
        return confirm;
    }

    private void OpenLink(Variant meta)
    {
        string target = meta.AsString();
        if (target == "open-saves" && SaveRoot is not null)
        {
            try { ClientFolderAccess.Open(SaveRoot); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            { OS.Alert($"请手动打开存档目录：\n{SaveRoot}\n{e.Message}", "无法打开目录"); }
            return;
        }
        if (!Uri.TryCreate(target, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return;
        if (OS.ShellOpen(uri.AbsoluteUri) != Error.Ok)
            GD.PushWarning($"无法打开公告链接：{uri.AbsoluteUri}");
    }

    public override void _Draw()
    {
        var frame = new Rect2(52, 38, 920, 692);
        DrawRect(frame, new("162431"));
        DrawRect(frame, new("947849"), false);
        DrawRect(frame.Grow(-7), new("584e3e"), false);
        var gold = new Color("dab578");
        foreach (int x in new[] { -1, 1 })
        {
            foreach (int y in new[] { -1, 1 })
            {
                var corner = frame.GetCenter() + new Vector2(x, y) * frame.Size / 2;
                DrawPolyline([corner - new Vector2(48 * x, 0), corner - new Vector2(15 * x, 0),
                    corner - new Vector2(15 * x, 15 * y), corner - new Vector2(0, 15 * y),
                    corner - new Vector2(0, 48 * y)], gold, 2);
            }
            var center = _title.GetRect().GetCenter();
            float inset = _title.GetMinimumSize().X / 2 + 38;
            if (inset >= 360) continue;
            var point = center + new Vector2(x * inset, 0);
            DrawLine(point, center + new Vector2(x * Math.Min(380, inset + 176), 0), new("947849"));
            DrawColoredPolygon([point + Vector2.Up * 5, point + Vector2.Right * 8,
                point + Vector2.Down * 5, point + Vector2.Left * 8], gold);
        }
    }
}
