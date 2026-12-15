using System.Collections.Concurrent;
using Godot;
using San9.Content.Authoring;
using San9.Content.Images;
using San9.Content.Interface;
using San9.Core.Domain;
using San9.Rendering;

namespace San9.Client.Godot;

internal sealed class FlagTextures(InterfaceSkin skin)
{
    private const string GlyphPrefix = "@flags/glyph-";
    internal static bool IsGlyphAtlas(ImageFile file) => file.Path.StartsWith(GlyphPrefix, StringComparison.Ordinal);

    private readonly Dictionary<string, ImageAsset?> _frames = [];
    private readonly Dictionary<string, FlagInk?> _letters = [];
    private readonly ConcurrentDictionary<ImageFile, Func<PngImage>> _atlases = new();
    private Font? _font;
    private bool Enabled { get; set; } = true;
    public bool Traditional { get; private set; } = true;
    private int LetterScale { get; set; } = 2;

    public bool Configure(bool enabled, bool traditional, bool highResolution)
    {
        int scale = highResolution ? 2 : 1;
        if ((Enabled, Traditional, LetterScale) == (enabled, traditional, scale)) return false;
        (Enabled, Traditional, LetterScale) = (enabled, traditional, scale);
        _frames.Clear();
        return true;
    }

    public PngImage? Preview(Font font, string text, int color, int row, int phase) =>
        skin.Flags is { } pattern && Rasterize(text, font) is { } stamp
            ? FlagFrames.Letter(pattern, stamp, FlagVisuals.GlyphInk(color) == 1, (row, phase), LetterScale)
            : null;

    // The decoder runs on a worker. Only immutable managed inputs are captured by atlas factories.
    public PngImage? Load(ImageFile file) => _atlases.TryGetValue(file, out var generate) ? generate() : null;
    public bool Supports(string text) => skin.Flags is not null && Ink(text) is not null;

    public ImageAsset? Resolve(string id)
    {
        if (skin.Flags is not { } pattern) return null;
        if (!_frames.TryGetValue(id, out var asset)) _frames[id] = asset = Frame(pattern, id);
        return asset;
    }

    private ImageAsset? Frame(FlagPattern pattern, string id)
    {
        var parts = id.Split('-');
        int start = parts[0] == "unit" ? 3 : 1;
        if (parts.Length < start + 3 || !int.TryParse(parts[^1], out int phase) || (uint)phase >= FlagPattern.Frames)
            return null;
        int row = parts[^2] == "winter" ? 5 : 1;
        if (start == 3 && (!int.TryParse(parts[2], out row) || (uint)row >= FlagPattern.Rows)) return null;
        var file = parts[start] switch
        {
            "cloth" when int.TryParse(parts[start + 1], out int color) => ClothAtlas(pattern, color),
            "glyph" when parts[start + 1] is "0" or "1" && int.TryParse(parts[start + 2], out int glyph) =>
                LetterAtlas(pattern, glyph, parts[start + 1] == "1"),
            _ => null
        };
        // Regions stay in logical coordinates. TextureService sets the size on upload.
        return file is null ? null : new(id, file, phase * FlagFrames.CellWidth, row * FlagFrames.CellHeight,
            FlagFrames.CellWidth, FlagFrames.CellHeight);
    }

    private ImageFile? ClothAtlas(FlagPattern pattern, int color)
    {
        if (!ForceColors.IsSelectable(color) || !Enabled && !ForceColors.IsRgb(color)) return null;
        var file = new ImageFile($"@flags/cloth-{color}", FlagFrames.AtlasWidth, FlagFrames.AtlasHeight, 4);
        if (_atlases.ContainsKey(file)) return file;
        int rgb = Convert.ToInt32(skin.ForceRgb(color), 16);
        bool gold = pattern.GoldColors.Contains(color) || ForceColors.IsRgb(color);
        var dye = pattern.Dyes.GetValueOrDefault(color);
        _atlases.TryAdd(file, () => FlagFrames.Cloth(pattern, rgb, gold, dye));
        return file;
    }

    private ImageFile? LetterAtlas(FlagPattern pattern, int glyph, bool reversed)
    {
        bool custom = FlagLetter.IsDynamic(glyph);
        if (!Enabled && !custom) return null;
        string? text = custom ? FlagLetter.Text(glyph) : pattern.Letter(glyph, Traditional);
        if (text is null) return null;
        // Pending worker jobs keep the scale and glyph selected when this atlas was requested.
        int scale = LetterScale;
        var file = new ImageFile($"{GlyphPrefix}{scale}x-{(reversed ? 1 : 0)}-{char.ConvertToUtf32(text, 0)}",
            FlagFrames.AtlasWidth * scale, FlagFrames.AtlasHeight * scale, 4);
        if (_atlases.ContainsKey(file)) return file;
        var stamp = Ink(text);
        if (stamp is null && !custom) return null;
        stamp ??= FlagInk.Create([0], 1, 1);
        _atlases.TryAdd(file, () => FlagFrames.Letter(pattern, stamp, reversed, scale: scale));
        return file;
    }

    private FlagInk? Ink(string text)
    {
        if (_letters.TryGetValue(text, out var stamp)) return stamp;
        _font ??= GameFonts.Create(GameFonts.FlagFamily, GD.Load<Font>("res://assets/LXGWWenKaiMonoGBLite-Medium.ttf"));
        return _letters[text] = Rasterize(text, _font);
    }

    internal static FlagInk? Rasterize(string text, Font font)
    {
        if (!System.Text.Rune.TryGetRuneAt(text, 0, out var rune)) return null;
        var server = TextServerManager.GetPrimaryInterface();
        var size = new Vector2I(144, 0);
        foreach (var rid in font.GetRids().Concat(font.Fallbacks.SelectMany(f => f.GetRids())))
        {
            if (!server.FontHasChar(rid, rune.Value)) continue;
            long glyph = server.FontGetGlyphIndex(rid, size.X, rune.Value, 0);
            server.FontRenderGlyph(rid, size, glyph);
            long page = server.FontGetGlyphTextureIdx(rid, size, glyph);
            if (page < 0) continue;
            var uv = server.FontGetGlyphUVRect(rid, size, glyph);
            var image = server.FontGetTextureImage(rid, size, page);
            int width = (int)uv.Size.X, height = (int)uv.Size.Y;
            if (image is null || width < 1 || height < 1) continue;
            byte[] alpha = new byte[width * height];
            for (int y = 0; y < height; ++y)
            for (int x = 0; x < width; ++x)
                alpha[y * width + x] = (byte)image.GetPixel((int)uv.Position.X + x, (int)uv.Position.Y + y).A8;
            if (alpha.Any(a => a != 0)) return FlagInk.Create(alpha, width, height, size.X);
        }
        return null;
    }
}
