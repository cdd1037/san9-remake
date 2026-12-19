using San9.Content.Authoring;
using San9.Content.Interface;
using San9.Content.Maps;
using San9.Core.Domain;
using San9.Rendering;

namespace San9.Client.Godot.Tests;

public sealed class ForceVisualTests
{
    [Fact]
    public void ExtraClipsKeepFacingSeasonAndTimingWithoutReplacingOriginals()
    {
        var source = new MapAnimationClip("flag-cloth-0", ["flag-cloth-0-0"], 142,
            new() { ["autumn"] = ["flag-cloth-0-autumn-winter-0"] });
        var clips = FlagVisuals.Clips([source, new("unit-flag-7-glyph-1-0", ["unit-flag-7-glyph-1-0-2"], 142, [])]);
        var id = $"flag-cloth-{ForceColors.FromRgb(0)}";
        var cloth = clips[id];
        Assert.Same(source, clips[source.Id]);
        Assert.Same(cloth, clips[id]);
        Assert.Equal(142, cloth.FrameMilliseconds);
        Assert.Equal(id + "-0", Assert.Single(cloth.Frames));
        Assert.Equal(id + "-autumn-winter-0", Assert.Single(cloth.SeasonFrames["autumn"]));
        Assert.False(clips.ContainsKey("flag-cloth-51"));
        int glyph = FlagLetter.Initial("岳飞");
        Assert.Equal("岳", FlagLetter.Text(glyph));
        string letter = FlagVisuals.Layers(7, ForceColors.FromRgb(0xffffff), glyph).ElementAt(2);
        Assert.True(clips.TryGetValue(letter, out var clip));
        Assert.Equal(letter + "-2", Assert.Single(clip.Frames));
        Assert.Equal(0, FlagVisuals.GlyphInk(ForceColors.FromRgb(0)));
        Assert.Equal(-1, FlagLetter.Initial("A"));
    }

    [Fact]
    public void FlagFontAndScriptChoicesAreIndependent()
    {
        string[] families = ["KaiTi", "Another"];
        Assert.Equal("KaiTi", GameFonts.ResolveFlagFamily(null, families));
        Assert.Equal("Another", GameFonts.ResolveFlagFamily("Another", families));
        Assert.Equal("", GameFonts.ResolveFlagFamily("", families));
        Assert.Equal("", GameFonts.ResolveFlagFamily("Removed", families));
        var pattern = new FlagPattern([], [], [], [], new() { [0] = "帥", [1] = "曹" })
        { SimplifiedLetters = new() { [0] = "帅" } };
        Assert.Equal("帥", pattern.Letter(0, true));
        Assert.Equal("帅", pattern.Letter(0, false));
        Assert.Equal("曹", pattern.Letter(1, false));
        Assert.Null(pattern.Letter(2, false));
    }

    [Fact]
    public void FlagSettingsInvalidateFrameLookupsButPreserveCustomCloth()
    {
        var flags = new FlagTextures(new InterfaceSkin(InterfaceSkin.CurrentSchemaVersion, [], [],
            new() { ["overview-force-0"] = "112233" }, []) { Flags = new([], [], [], [], []) });
        const string winter = "flag-cloth-0-autumn-winter-2";
        string custom = $"unit-flag-1-cloth-{ForceColors.FromRgb(0x112233)}-0";
        var builtIn = flags.Resolve(winter)!;
        Assert.Equal((2 * FlagFrames.CellWidth, 5 * FlagFrames.CellHeight), (builtIn.X, builtIn.Y));
        Assert.False(flags.Configure(true, true, true));
        Assert.Same(builtIn, flags.Resolve(winter));
        var extra = flags.Resolve(custom);
        Assert.NotNull(extra);
        Assert.True(flags.Configure(false, true, true));
        Assert.Null(flags.Resolve(winter));
        Assert.Equal(extra, flags.Resolve(custom));
        Assert.True(flags.Configure(true, true, true));
        Assert.Equal(builtIn, flags.Resolve(winter));
    }

    [Fact]
    public void CroppedGlyphKeepsItsMarginsWithoutChangingMotion()
    {
        var alpha = Enumerable.Repeat((byte)255, 64 * 64).ToArray();
        var full = FlagInk.Create(alpha, 64, 64, 64);
        var compact = FlagInk.Create(alpha, 64, 64, 96);
        Assert.True(compact.Size > full.Size);
        Assert.Equal(full.Ink, compact.Ink);
        Assert.Equal(full.Backing, compact.Backing);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public void GeneratedAtlasPreservesClearFacingsAndAllFourClothPhases(bool reversed, int scale)
    {
        var directions = Enumerable.Repeat(new FlagDirection(3, 2), FlagPattern.Rows).ToArray();
        var pattern = new FlagPattern(Enumerable.Repeat((byte)128, FlagPattern.Area).ToArray(),
            new byte[FlagPattern.Area * 3], directions, [], []);
        pattern.Validate();
        var cloth = FlagFrames.Cloth(pattern, 0x1188bb, false);
        var ink = FlagInk.Create(Enumerable.Repeat((byte)255, 64).ToArray(), 8, 8);
        var glyph = FlagFrames.Letter(pattern, ink, reversed, scale: scale);
        Assert.Equal((cloth.Width * scale, cloth.Height * scale), (glyph.Width, glyph.Height));
        var firstFrames = new byte[FlagPattern.Rows][];
        for (int row = 0; row < 8; row++)
        for (int phase = 0; phase < 4; phase++)
        {
            int origin = 4 * (row * FlagFrames.CellHeight * cloth.Width + phase * FlagFrames.CellWidth);
            int center = origin + 4 * (22 * cloth.Width + 19);
            Assert.Equal(0, cloth.Pixels[origin + 3]);
            Assert.Equal(255, cloth.Pixels[center + 3]);
            var sample = FlagFrames.Letter(pattern, ink, reversed, (row, phase), scale);
            Assert.Equal((FlagFrames.CellWidth * scale, FlagFrames.CellHeight * scale), (sample.Width, sample.Height));
            int glyphOrigin = 4 * (row * sample.Height * glyph.Width + phase * sample.Width);
            if (phase == 0) firstFrames[row] = sample.Pixels;
            else if (row is not (3 or 7)) Assert.False(sample.Pixels.AsSpan().SequenceEqual(firstFrames[row]));
            for (int y = 0; y < sample.Height; y++)
            {
                int offset = glyphOrigin + 4 * y * glyph.Width;
                Assert.True(glyph.Pixels.AsSpan(offset, 4 * sample.Width)
                    .SequenceEqual(sample.Pixels.AsSpan(4 * y * sample.Width, 4 * sample.Width)));
            }
            Assert.Equal(row is not (3 or 7), sample.Pixels.Any(b => b != 0));
        }
    }

    [Fact]
    public void GeneratedMarkersRetainCustomColorAndInteractionStates()
    {
        foreach (var shape in Enum.GetValues<ForceMarker>())
        {
            var marker = ForceMarkers.Draw(shape, 0x112233);
            int center = 4 * ((marker.Width + 1) * (marker.Width / 2));
            Assert.Equal(new byte[] { 17, 34, 51, 255 }, marker.Pixels[center..(center + 4)]);
            Assert.Equal(0, marker.Pixels[3]);
        }
        var frames = Enumerable.Range(0, 4).Select(i => ForceMarkers.Draw(ForceMarker.Information, 0x112233, i)).ToArray();
        Assert.Equal(4, frames.Select(f => Convert.ToHexString(f.Pixels)).Distinct().Count());
        Assert.Equal(frames[3].Pixels, ForceMarkers.Draw(ForceMarker.Information, 0xffffff, 3).Pixels);
    }

    [Fact]
    public void CityRimKeepsTwoTonesAndSaturatedColor()
    {
        var city = ForceMarkers.Draw(ForceMarker.City, 0x308010);
        int outer = 4 * (2 * city.Width + city.Width / 2);
        int inner = outer + 4 * city.Width;
        Assert.True(city.Pixels[inner + 1] > city.Pixels[outer + 1]);
        Assert.True(city.Pixels[outer + 1] > 0x80);
        Assert.True(city.Pixels[inner + 2] < city.Pixels[inner + 1] / 4);

        foreach (int rgb in new[] { 0, 0xffffff })
        {
            var pixels = ForceMarkers.Draw(ForceMarker.City, rgb).Pixels;
            Assert.NotEqual(pixels[outer], pixels[inner]);
            Assert.NotEqual((byte)(rgb & 255), pixels[inner]);
        }
    }
}
