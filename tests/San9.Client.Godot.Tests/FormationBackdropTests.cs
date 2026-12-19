using San9.Content.Scenarios;

namespace San9.Client.Godot.Tests;

public sealed class FormationBackdropTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PatternUsesGrayAsInkAndClearingRestoresTheSameBoard(bool mini)
    {
        int width = mini ? 120 : 432, height = mini ? 120 : 264;
        var board = new FormationPresentation(1, 1, [], 0, 0, null, null);
        using var backdrop = new FormationBackdrop(mini);
        var original = backdrop.Pixels(board);
        var tinted = backdrop.Pixels(board, new(3, 1, 1, [255, 0, 128]));
        int Red(int x)
        {
            int index = (height / 2 * width + x) * 3;
            return tinted[index] - original[index];
        }
        Assert.True(Red(width / 6) > Red(width * 5 / 6));
        Assert.True(Red(width * 5 / 6) > 0);
        Assert.Equal(0, Red(width / 2));
        Assert.Equal(original, backdrop.Pixels(board));
    }

    [Theory]
    [InlineData(false, 3)]
    [InlineData(true, 3)]
    [InlineData(false, 5)]
    [InlineData(true, 5)]
    public void ChangingSlotsOnlyLightsTheSpecifiedCells(bool mini, int columns)
    {
        int width = mini ? 120 : 432, height = mini ? 120 : 264;
        var layout = new FormationPresentation(columns, 3, columns == 3
            ? [new(1, 0), new(1, 1), new(0, 2), new(1, 2), new(2, 2)]
            : [new(0, 1), new(1, 1), new(2, 1), new(3, 1), new(4, 1)], 0, 0, null, null);
        using var backdrop = new FormationBackdrop(mini);
        var unlit = backdrop.Pixels(layout with { Slots = [] });
        var lit = backdrop.Pixels(layout);
        Assert.Equal(width * height * 3, lit.Length);
        var changed = new HashSet<FormationSlot>();
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int offset = (y * width + x) * 3;
            if (!unlit.AsSpan(offset, 3).SequenceEqual(lit.AsSpan(offset, 3)))
                changed.Add(new(x * columns / width, y * 3 / height));
        }
        Assert.True(changed.SetEquals(layout.Slots));
    }
}
