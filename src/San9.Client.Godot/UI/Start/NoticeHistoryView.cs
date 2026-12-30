using Godot;
using San9.Client.Godot.Persistence;

namespace San9.Client.Godot;

internal partial class NoticeHistoryView : FixedPage
{
    public ClientDataPaths DataPaths { get; init; } = null!;
    public Action Read { get; init; } = null!;

    public override void _Ready()
    {
        AddChild(new ViewportFill { Color = new("070e19ad") });
        int height = 72 * Math.Min(StartupNotice.Active.Count, 6);
        var panel = new Panel { Size = new(680, height + 194), Position = new(172, 287 - height / 2) };
        panel.AddThemeStyleboxOverride("panel", ContentEditorStyle.Surface("162431", "b18d58"));
        AddChild(panel);
        var title = Text("游戏公告", 30, "ffe1a3");
        title.HorizontalAlignment = HorizontalAlignment.Center;
        title.Position = new(0, 20);
        title.Size = new(680, 44);
        panel.AddChild(title);

        var scroll = new ScrollContainer
        {
            Position = new(30, 84), Size = new(620, height), FollowFocus = true,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        panel.AddChild(scroll);
        var list = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        list.AddThemeConstantOverride("separation", 8);
        scroll.AddChild(list);
        foreach (var notice in StartupNotice.Active.OrderByDescending(n => n.Published))
            list.AddChild(Entry(notice));

        var close = StartupNoticeView.ActionButton("关闭", new(220, height + 112));
        close.Pressed += QueueFree;
        panel.AddChild(close);
    }

    private Button Entry(StartupNotice notice)
    {
        var row = new Button
        {
            Name = notice.Id, Text = notice.Title, Alignment = HorizontalAlignment.Left,
            CustomMinimumSize = new(0, 64), ClipText = true
        };
        row.AddThemeFontSizeOverride("font_size", 23);
        foreach (var (state, fill) in new[] { ("normal", "1d3040"), ("hover", "294356"), ("pressed", "152733"), ("focus", "00000000") })
        {
            var style = ContentEditorStyle.Surface(fill, state == "focus" ? "dab578" : "415665");
            style.ContentMarginLeft = 108;
            style.ContentMarginRight = 158;
            row.AddThemeStyleboxOverride(state, style);
        }
        var kind = Text(notice.Important ? "重要" : "普通", 18, notice.Important ? "ffab8d" : "8ddbd1");
        kind.Position = new(36, 0);
        kind.Size = new(60, 64);
        row.AddChild(kind);
        var date = Text(notice.Published.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), 18, "b6c6d3");
        row.AddChild(date);
        date.SetAnchorsAndOffsetsPreset(LayoutPreset.CenterRight);
        date.Position -= new Vector2(24, 0);
        var dot = UnreadDot(new(18, 32));
        dot.Visible = !notice.IsAcknowledged(DataPaths);
        row.AddChild(dot);
        row.Pressed += () =>
        {
            AddChild(new StartupNoticeView { Name = "NoticeDetail", Notice = notice, Reviewing = true, SaveRoot = DataPaths.SaveRoot });
            if (notice.Important || !dot.Visible) return;
            notice.Acknowledge(DataPaths, message => GD.PushWarning(message));
            dot.Visible = !notice.IsAcknowledged(DataPaths);
            Read();
        };
        return row;
    }

    private static Label Text(string text, int size, string color)
    {
        var label = new Label { Text = text, VerticalAlignment = VerticalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", new(color));
        return label;
    }

    internal static Control UnreadDot(Vector2 at)
    {
        var dot = new Control { Name = "Unread", Position = at, MouseFilter = MouseFilterEnum.Ignore };
        dot.Draw += () =>
        {
            dot.DrawCircle(Vector2.Zero, 7, new("411d18"), antialiased: true);
            dot.DrawCircle(Vector2.Zero, 5, new("ff5548"), antialiased: true);
        };
        return dot;
    }

    internal static bool IsBack(InputEvent input) =>
        input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } or
            InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Right };

    public override void _Input(InputEvent input)
    {
        if (!IsBack(input)) return;
        GetViewport().SetInputAsHandled();
        QueueFree();
    }
}
