using Godot;
using San9.Rendering;

namespace San9.Client.Godot;

public partial class FlagPreview : Control
{
    public TextureService Service { get; init; } = null!;
    public int Glyph { get; init; } = -1;
    public int ColorCode { get; init; }
    public float PreviewScale { get; init; } = 1;
    private TextureScope? _textures;
    private string[] _frames = [];
    private ImageTexture? _letter;
    private const int Facing = 5, Phase = 3;

    internal void PreviewLetter(Font font, string text)
    {
        _letter?.Dispose();
        _letter = Service.PreviewLetter(font, text, ColorCode, Facing, Phase);
        QueueRedraw();
    }

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        CustomMinimumSize = Size = new Vector2(FlagFrames.CellWidth, FlagFrames.CellHeight) * PreviewScale;
        _frames = FlagVisuals.Layers(Facing, ColorCode, Glyph).Select(layer => Service.AnimationClips[layer].Frames[Phase]).ToArray();
        _textures = Service.CreateScope(Service.MapAssets); _textures.Request(_frames);
    }

    public override void _Draw()
    {
        if (_textures is null) return;
        DrawSetTransform(Vector2.Zero, 0, Vector2.One * PreviewScale);
        for (int i = 0; i < _frames.Length; i++)
        {
            if (_letter is not null && i == _frames.Length - 1) DrawTexture(_letter, Vector2.Zero);
            DrawTexture(_textures.Get(_frames[i], this), Vector2.Zero);
        }
        DrawSetTransform(Vector2.Zero);
    }

    public override void _ExitTree()
    {
        _letter?.Dispose();
        _textures?.Dispose();
    }
}
