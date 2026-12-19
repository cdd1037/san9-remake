using Godot;
using San9.Application.Presentation;
using San9.Core.Simulation;

namespace San9.Client.Godot;

/// <summary>The same student sheet is used for an order and for inspection from the information menu.</summary>
public partial class TrainingReportView : FixedPage
{
    public TrainingReport Report { get; init; } = null!;
    public TextureScope Textures { get; init; } = null!;
    public TextureService Service { get; init; } = null!;
    public string? Prompt { get; init; }
    public IReadOnlyList<(string Title, Action Choose)> Options { get; init; } = [];
    public Action? Closed { get; init; }
    private readonly GameTextPresenter _text = new();
    private StyleBoxTexture _frame = null!;
    private static readonly Color Ink = new("31271d"), Accent = new("87381e"), Growth = new("205b46");

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop;
        _frame = new()
        {
            Texture = Textures.Get("dialog-frame", this),
            TextureMarginLeft = 96, TextureMarginRight = 96, TextureMarginTop = 56, TextureMarginBottom = 56,
            AxisStretchHorizontal = StyleBoxTexture.AxisStretchMode.Tile,
            AxisStretchVertical = StyleBoxTexture.AxisStretchMode.Tile
        };
        Label("小兵培养", 128, 81, 144, Accent, 26);
        Label(Report.Name, 290, 81, 196, Ink, 26);
        Label(Report.Profile, 492, 81, 200);
        Label(Report.Progress, 692, 81, 204, Accent, align: HorizontalAlignment.Right);
        AddChild(new AsyncPortrait { Service = Service, Role = Report.Portrait, Position = new(130, 135),
            Size = new(176, 176), MouseFilter = MouseFilterEnum.Ignore });
        Label("举荐", 336, 136, 48, Accent);
        Label(Report.Discoverer, 390, 136, 130);
        Label("导师", 524, 136, 48, Accent);
        Label(Report.Mentor, 578, 136, 138);
        Label("方针", 732, 136, 48, Accent);
        Label(Report.Policy, 788, 136, 96);
        var a = Report.Current;
        var g = Report.Gain;
        var caps = Report.Caps;
        Ability("统率", 336, 194, a.Leadership, g.Leadership, caps.Leadership);
        Ability("武力", 630, 194, a.War, g.War, caps.War);
        Ability("智力", 336, 258, a.Intelligence, g.Intelligence, caps.Intelligence);
        Ability("政治", 630, 258, a.Politics, g.Politics, caps.Politics);

        bool introduction = Report.Stage == TraineeStage.Waiting;
        Label("能力", 130, 343, 60, Accent);
        Label(introduction ? "现在" : "成果", 201, 343, 60, Accent);
        Label(introduction ? "资质" : "余力", 272, 343, 60, Accent);
        for (int i = 0; i < Report.Ratings.Length; i++)
        {
            var row = Report.Ratings[i];
            int y = 373 + i * 25;
            Label(row.Ability, 130, y, 60, size: 17);
            Label(row.Assessment, 201, y, 60, size: 17);
            Label(row.Potential, 272, y, 60, Growth, 17);
        }
        Label("经历", 130, 484, 138, Accent);
        for (int i = 0; i < Report.History.Length; i++)
            Label(Report.History[i], 130, 512 + i * 28, 208, size: 17);
        if (Report.History.Length == 0) Label("—", 130, 512, 206, size: 17);
        Label("类别", 360, 343, 54, Accent);
        Label("熟练", 422, 343, 60, Accent, align: HorizontalAlignment.Right);
        Label("精通", 508, 343, 64, Accent, align: HorizontalAlignment.Center);
        Label("习得兵法", 596, 343, 254, Accent);
        for (int i = 0; i < Report.Categories.Length; i++)
        {
            var c = Report.Categories[i];
            int y = 373 + i * 25;
            Label(c.Name, 360, y, 60, size: 17);
            Label(c.Proficiency.ToString(), 422, y, 60, size: 17, align: HorizontalAlignment.Right);
            if (c.Mastered) Label("☆", 508, y, 64, Growth, 17, HorizontalAlignment.Center);
            Label(c.Tactics.Length == 0 ? "—" : c.Tactics, 596, y, 302, size: 17);
        }
        if (Prompt is not null) Label(Prompt, 116, 612, 792, Accent, 19, HorizontalAlignment.Center);
        int buttonY = Prompt is null ? 632 : 652;
        int count = Math.Max(1, Options.Count);
        int width = Math.Min(208, (784 - (count - 1) * 12) / count);
        int left = (1024 - width * count - (count - 1) * 12) / 2;
        for (int i = 0; i < count; i++)
        {
            var button = new InformationMenuButton
            {
                Textures = Textures, SkinPrefix = "decision-choice", Title = Options.Count == 0 ? "关闭" : Options[i].Title,
                Size = new(width, 32), Position = new(left + i * (width + 12), buttonY),
                TextStyle = (hover, pressed, disabled) => GameTextStyles.InformationMenu(hover, pressed, disabled) with { FontSize = 20 }
            };
            button.Pressed += Options.Count == 0 ? Closed! : Options[i].Choose;
            AddChild(button);
        }
    }

    private void Ability(string name, int x, int y, int current, int gain, int cap)
    {
        const int width = 236;
        Label(name, x, y, 56, Accent, 21);
        Label(current.ToString(), x + 74, y, 66, Ink, 25, HorizontalAlignment.Right);
        if (gain > 0) Label($"(+{gain})", x + 148, y + 4, 74, Growth);

        float end = width * cap / 100f;
        Bar(0, 0, width, 6, new("4a30182a"));
        Bar(0, 0, width * current / 100f, 6, new("936238"));
        Bar(end - 1, -4, 2, 14, Accent);

        void Bar(float left, int top, float length, int height, Color color) => AddChild(new ColorRect
        {
            Color = color, Position = new(x + left, y + 39 + top), Size = new(length, height),
            MouseFilter = MouseFilterEnum.Ignore
        });
    }

    private void Label(string value, int x, int y, int width, Color? color = null, int size = 18,
        HorizontalAlignment align = HorizontalAlignment.Left)
    {
        var label = new Label { Text = value, Position = new(x, y), Size = new(width, size > 21 ? 34 : 26),
            HorizontalAlignment = align, VerticalAlignment = VerticalAlignment.Center, ClipText = true,
            MouseFilter = MouseFilterEnum.Ignore };
        AddChild(label);
        _text.Apply(label, new(size, color ?? Ink, GameTextEffect.None, Colors.Transparent));
    }

    public override void _Draw()
    {
        DrawStyleBox(_frame, new(64, 34, 896, 696));
        var line = new Color("80533378");
        foreach (int y in new[] { 122, 327, 605 }) DrawLine(new(124, y), new(900, y), line);
        DrawLine(new(130, 478), new(317, 478), line);
        DrawLine(new(342, 341), new(342, 590), line);
        DrawRect(new(128, 133, 180, 180), line, false, 2);
        for (int i = 0; i < 9; i += 2) DrawRect(new(354, 374 + i * 25, 546, 25), new Color("70492910"));
    }

    public override void _Input(InputEvent input)
    {
        if (Closed is null || input is not (InputEventKey { Pressed: true, Keycode: Key.Escape } or
            InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right })) return;
        GetViewport().SetInputAsHandled();
        Closed();
    }

    public override void _ExitTree() { _text.Dispose(); _frame.Dispose(); }
}
