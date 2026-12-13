using Godot;
using San9.Application.Presentation;
using San9.Content.Interface;
using San9.Rendering;

namespace San9.Client.Godot;

/// <summary>Native three-part map speech surface. Its message is already produced; repaint only moves it.</summary>
public partial class MapSpeechView : Control
{
    public MapSpeechMessage Message { get; init; } = null!;
    public TextureService Service { get; init; } = null!;
    public TextureScope Textures { get; init; } = null!;
    public InterfaceSkin Skin { get; init; } = null!;
    private AsyncPortrait _portrait = null!;
    private readonly GameTextPresenter _text = new();
    private MapSpeechPlacement _placement;
    private readonly MapSpeechLayoutCache _layout = new();
    public float FrameWidth { get; private set; }
    public bool ResourcesReady => Textures.IsReady && _portrait.IsResourceReady;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        _placement = Message.Placement;
        _portrait = new() { Service = Service, Role = $"information-person-{Message.SpeakerId}",
            View = San9.Content.Images.PortraitView.Face, Position = new(52,25), Size = new(32,40), MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_portrait);
        var name = new Label { Text = Message.SpeakerName, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(name);
        _text.ApplyAtGlyphCell(name, new(16,new(Skin.Colors["map-speech-text"]),GameTextEffect.Shadow,new(Skin.Colors["map-speech-name-shadow"])),new(106,23));
        var body = new GameRichTextLabel { Textures = Textures, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(body);
        body.PresentAtGlyphCell(Message.Message.BbCode,new(12,new(Skin.Colors["map-speech-text"]),GameTextEffect.None,Colors.Transparent),new(92,41));
        body.AddThemeConstantOverride("line_separation",GameTextMetrics.LineSpacing(body.GetThemeFont("normal_font"),12)+2);
        body.Size = new(body.GetContentWidth(),body.GetContentHeight());
        float layoutWidth = body.Size.X+148;
        float left = Textures.Assets[MapSpeechSkin.Role(_placement,"left")].Width;
        float right = Textures.Assets[MapSpeechSkin.Role(_placement,"right")].Width;
        float tile = Textures.Assets[MapSpeechSkin.Role(_placement,"middle")].Width;
        FrameWidth = left + right + Math.Max(0,MathF.Ceiling((layoutWidth-left-right)/tile))*tile;
        Size = new(FrameWidth,108);
        if (Message.ForceColorCode is int color)
        {
            AddChild(new ColorRect { Position = new(95,26), Size = new(10,10), Color = new("080808"), MouseFilter = MouseFilterEnum.Ignore });
            AddChild(new ColorRect { Position = new(96,27), Size = new(8,8), Color = new(Skin.Colors[$"overview-force-{color}"]), MouseFilter = MouseFilterEnum.Ignore });
        }
    }

    public void Place(Vector2 anchor, OverlayBounds viewport, IReadOnlyList<OverlayBounds> hud,
        IReadOnlyList<OverlayBounds> speechHits, MapSpeechPlacement? preferred = null)
    {
        var layout = _layout.Place(anchor.X, anchor.Y, FrameWidth, preferred ?? _placement, viewport, hud, speechHits);
        bool changed = _placement != layout.Placement;
        _placement = layout.Placement;
        Position = new((float)layout.Bounds.X, (float)layout.Bounds.Y);
        if (changed) QueueRedraw();
    }

    public bool Contains(Vector2 point) => new Rect2(Position+new Vector2(38,20),new(FrameWidth-54,48)).HasPoint(point);
    public OverlayBounds HitBounds => MapSpeechLayout.HitBounds(new(Position.X, Position.Y, FrameWidth, 108));

    public override void _Draw()
    {
        var left = Textures.Get(MapSpeechSkin.Role(_placement,"left"), this);
        var middle = Textures.Get(MapSpeechSkin.Role(_placement,"middle"), this);
        var right = Textures.Get(MapSpeechSkin.Role(_placement,"right"), this);
        DrawTexture(left,Vector2.Zero);
        for (float x=left.GetWidth();x<FrameWidth-right.GetWidth();x+=middle.GetWidth()) DrawTexture(middle,new(x,0));
        DrawTexture(right,new(FrameWidth-right.GetWidth(),0));
    }

    public override void _ExitTree() => _text.Dispose();
}
