namespace San9.Content.Interface;

public sealed record FlagDirection(int X, int Y);

/// <summary>Eight rows of four 32 by 40 frames. Zero shade is transparent. Trim holds a separate RGB layer.</summary>
public sealed record FlagPattern(byte[] Shade, byte[] Trim, FlagDirection[] Directions,
    int[] GoldColors, Dictionary<int, string> Letters)
{
    // Per-preset cloth dyes sampled at equal intervals along the shared lighting curve.
    public Dictionary<int, byte[]> Dyes { get; init; } = [];
    public Dictionary<int, string> SimplifiedLetters { get; init; } = [];

    public string? Letter(int glyph, bool traditional) =>
        !traditional && SimplifiedLetters.TryGetValue(glyph, out var simplified) ? simplified : Letters.GetValueOrDefault(glyph);

    public const int DyeSteps = 32;
    public const int Width = 32, Height = 40, Frames = 4, Rows = 8;
    public const int Stride = Width * Frames, Area = Stride * Height * Rows;

    public void Validate()
    {
        if (Shade is null || Trim is null || Directions is null || GoldColors is null || Letters is null || SimplifiedLetters is null ||
            Shade.Length != Area || Trim.Length != Area * 3 || Directions.Length != Rows ||
            Directions.Any(d => d is null || d.X is < 0 or > 36 || d.Y is < 0 or > 12) ||
            Dyes is null || Dyes.Any(p => !Core.Domain.ForceColors.IsSelectable(p.Key) || p.Value?.Length != 3 * DyeSteps) ||
            GoldColors.Any(c => c is < 0 or >= 50) ||
            Letters.Concat(SimplifiedLetters).Any(p => p.Key < 0 || string.IsNullOrEmpty(p.Value) || !System.Text.Rune.TryGetRuneAt(p.Value, 0, out var c) || c.Utf16SequenceLength != p.Value.Length))
            throw new InvalidDataException("Invalid flag pattern.");
    }
}
