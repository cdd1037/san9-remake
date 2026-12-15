using System.Text;

namespace San9.Content.Authoring;

/// <summary>Keep imported glyph references separate from an authored Unicode scalar.</summary>
public static class FlagLetter
{
    private const int Tag = 0x200000;
    public static bool IsValid(int glyph) => glyph is >= -1 and <= 185 || IsDynamic(glyph);
    public static bool IsDynamic(int glyph) => glyph >= Tag && IsHan(glyph - Tag);
    public static string Text(int glyph) => new Rune(glyph - Tag).ToString();
    public static int Initial(string text) =>
        Rune.TryGetRuneAt(text, 0, out var first) && IsHan(first.Value) ? Tag + first.Value : -1;

    private static bool IsHan(int value) => value is >= 0x3400 and <= 0x4dbf or >= 0x4e00 and <= 0x9fff
        or >= 0xf900 and <= 0xfaff or >= 0x20000 and <= 0x2ee5f or >= 0x2f800 and <= 0x2fa1f
        or >= 0x30000 and <= 0x3347f;
}
