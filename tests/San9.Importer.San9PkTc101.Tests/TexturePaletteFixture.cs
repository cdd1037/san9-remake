using San9.Content.Images;
using San9.Importer.San9PkTc101.Images;

namespace San9.Importer.San9PkTc101.Tests;

internal static class TexturePaletteFixture
{
    internal static void AssertCoverage(byte[] exe, string archiveId, string sourceName,
        int imageCount, int paletteCount, int expectedVariants, Func<int, bool> usesPaletteAlpha)
    {
        byte[] images = Images(imageCount), palettes = Palettes(paletteCount);
        Dictionary<string, PngImage> decoded = [];
        byte[] Read(string path) => Path.GetFileName(path) switch
        {
            var file when file == $"G_{sourceName}.s9" => images,
            var file when file == $"P_{sourceName}.s9" => palettes,
            _ => throw new InvalidOperationException($"Unexpected source: {path}")
        };
        ImageAsset Save(string id, string path, TextureSourceImage source)
        {
            var image = source.Decode();
            decoded.Add(id, image);
            return new(id, path, image.Width, image.Height, image.Channels);
        }

        var library = TextureLibraryCompiler.Compile(exe, "synthetic", Read, Save, null,
            CancellationToken.None, archiveId);
        var archive = Assert.Single(library.Archives);
        Assert.Equal(expectedVariants, archive.Variants.Length);
        foreach (var variant in archive.Variants)
        {
            var image = decoded[variant.Image.Id];
            // Palette alpha preserves half coverage. Color-keyed bodies and effects must stay opaque.
            bool paletteCoverage = usesPaletteAlpha(variant.ImageIndex);
            Assert.Equal(new byte[] { 0, paletteCoverage ? (byte)128 : (byte)255, 255 },
                Enumerable.Range(0, 3).Select(i => image.Pixels[i * 4 + 3]).ToArray());
            Assert.EndsWith(paletteCoverage ? "/alpha/full/source.png" : "/key/full/source.png", variant.Image.Path);
            Assert.Equal(new byte[] { 40, 80, 120 }, image.Pixels.AsSpan(4, 3).ToArray());
        }
    }

    private static byte[] Images(int count)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(count);
        for (int i = 0; i < count; i++) writer.Write(4 + count * 4 + i * 19);
        for (int i = 0; i < count; i++)
        {
            writer.Write(19); writer.Write(3); writer.Write(3); writer.Write(1);
            writer.Write(new byte[] { 0, 1, 2 });
        }
        return stream.ToArray();
    }

    private static byte[] Palettes(int count)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(count);
        byte[] header = new byte[40];
        byte[] palette = new byte[1024];
        new byte[] { 0, 0, 0, 128, 40, 80, 120, 64, 80, 120, 160, 128 }.CopyTo(palette, 0);
        for (int i = 0; i < count; i++)
        {
            writer.Write(header);
            writer.Write(palette);
        }
        return stream.ToArray();
    }
}
