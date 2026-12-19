using System.Text.Json;
using San9.Content.Images;
using San9.Content.Interface;
using San9.Content.Packages;

namespace San9.Content.Tests;

public sealed class SharedIllustrationPackTests
{
    [Fact]
    public void FormationImportsCropAndBoundTheMaskWithoutNormalizingGrayLevels()
    {
        var gray = FormationPattern.Prepare(new(864, 432, 1, Enumerable.Repeat((byte)127, 864 * 432).ToArray()));
        Assert.Equal((432, 216, 1), (gray.Width, gray.Height, gray.Channels));
        Assert.False(gray.Pixels.AsSpan().ContainsAnyExcept((byte)127));
        var tall = FormationPattern.Prepare(new(400, 800, 1, Enumerable.Repeat((byte)255, 400 * 800).ToArray()));
        Assert.Equal((132, 264), (tall.Width, tall.Height));
        var white = FormationPattern.Prepare(new(2, 1, 3, [255, 255, 255, 0, 0, 0]));
        Assert.Equal(new byte[] { 255 }, white.Pixels);
        var cutout = FormationPattern.Prepare(new(2, 1, 4, [0, 0, 0, 0, 0, 0, 0, 128]));
        Assert.Equal(new byte[] { 128 }, cutout.Pixels);
        Assert.Throws<InvalidDataException>(() => FormationPattern.Prepare(new(1, 1, 1, [0])));
    }

    [Theory]
    [InlineData(-1, 6, 4)]
    [InlineData(0, 6, 4)]
    [InlineData(8, 0, 4)]
    [InlineData(8, 6, 2)]
    [InlineData(16385, 6, 4)]
    public void ImagesMustHaveValidDimensionsAndColorChannels(int width, int height, int channels)
    {
        var entry = new SharedIllustration("test", "插画", new("source.png", width, height, channels));
        Assert.Throws<InvalidDataException>(() => (SharedIllustrationPack.Empty with { Images = [entry] }).Validate());
    }

    [Fact]
    public void ResourcesHaveIndependentKeysAndRejectAmbiguousIdentitiesAndUnsafePaths()
    {
        var image = new SharedIllustration("test", "插画", new("source.png", 8, 6, 4));
        var pack = SharedIllustrationPack.Empty with { Images = [image, image with { Id = "other" }] };
        var catalog = pack.Resolve(Path.GetTempPath());
        Assert.NotEqual(catalog.Assets[0].Id, catalog.Assets[1].Id);
        Assert.Equal(catalog.Assets[0].File, catalog.Assets[1].File);
        Assert.Single(catalog.ImageSources);
        foreach (var invalid in new[] { pack with { Images = [image, image] },
            pack with { Images = [image with { Id = "../outside" }] },
            pack with { Images = [image with { Image = image.Image with { Path = "../outside.png" } }] },
            pack with { Images = [image with { Name = " " }] } })
            Assert.Throws<InvalidDataException>(invalid.Validate);
    }

    private static Task WriteTextureManifest(string root)
    {
        var ui = new ImageAsset("ui", "frame.png", 32, 32);
        var colors = Enumerable.Range(0, 52).Select(i => $"city-marker-{i}")
            .Concat(Enumerable.Range(0, 51).Select(i => $"overview-force-{i}"))
            .Concat(["roster-available", "roster-unavailable", "map-record-normal", "map-record-hover", "map-record-pressed", "map-speech-text", "map-speech-name-shadow"])
            .ToDictionary(s => s, _ => "F0F0F0");
        var skin = new InterfaceSkin(InterfaceSkin.CurrentSchemaVersion, [ui], InterfaceSkin.RequiredUiAssets.ToDictionary(s => s, _ => "ui"),
            colors, CursorDefinition.EdgeScrollRoles.ToDictionary(s => s, _ => new CursorDefinition("ui", 0, 0)));
        var textures = new TexturePackage(TexturePackage.CurrentSchemaVersion, 1, "test", [],
            new([], [], [], [], [], new int[288], new int[16], [], new byte[32]), skin, new(3, []), []);
        return File.WriteAllTextAsync(Path.Combine(root, "textures.json"), JsonSerializer.Serialize(textures, PackageFiles.JsonOptions));
    }

    [Fact]
    public async Task TextureLoadingMergesAvatarAndGrayscaleImageSourcesWithoutChangingTheBaseManifest()
    {
        string root = Path.Combine(Path.GetTempPath(), "san9-illustrations-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string manifest = Path.Combine(root, "textures.json");
            await WriteTextureManifest(root);
            var art = new SharedIllustration("one", "插画", new("art.png", 8, 6, 1));
            var pack = SharedIllustrationPack.Empty with { Images = [art] };
            await File.WriteAllBytesAsync(Path.Combine(root, "art.png"), new PngImage(8, 6, 1, new byte[8 * 6]).Encode());
            await File.WriteAllTextAsync(Path.Combine(root, "illustrations.json"), JsonSerializer.Serialize(pack, PackageFiles.JsonOptions));
            var avatar = new AuthoredPortrait("avatar", "头像", new("face.png", 240, 240, 3), new(0, 0), new(.1, .1));
            await File.WriteAllBytesAsync(Path.Combine(root, "face.png"), new PngImage(240, 240, 3, new byte[240 * 240 * 3]).Encode());
            await File.WriteAllTextAsync(Path.Combine(root, "portraits.json"), JsonSerializer.Serialize(PortraitPack.Empty with { Portraits = [avatar] }, PackageFiles.JsonOptions));
            byte[] baseline = await File.ReadAllBytesAsync(manifest);
            var loaded = await TexturePackageFiles.LoadAsync(root, portraitPackRoot: root, sharedIllustrationRoot: root);
            Assert.Equal(2, loaded.ImageSources.Count);
            Assert.Single(loaded.Portraits);
            var source = Assert.Single(loaded.SharedIllustrations.Assets);
            Assert.Equal("user/one", source.Id);
            Assert.Equal(Path.Combine(root, "art.png"), loaded.ImageSources[source.Path]);
            Assert.Equal(8, source.Width);
            Assert.Equal(6, source.Height);
            Assert.Equal(0, source.X);
            Assert.Equal(0, source.Y);
            Assert.Equal(baseline, await File.ReadAllBytesAsync(manifest));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ModArtworkKeepsDistinctPathsAndExplicitPortraitOverridesFollowLoadOrderThenPlayer()
    {
        string root = Directory.CreateTempSubdirectory("san9-textures-").FullName;
        static async Task Write<T>(string directory, string filename, T pack, byte value)
        {
            Directory.CreateDirectory(directory);
            await File.WriteAllBytesAsync(Path.Combine(directory, "image.png"),
                new PngImage(16, 16, 3, Enumerable.Repeat(value, 16 * 16 * 3).ToArray()).Encode());
            await File.WriteAllTextAsync(Path.Combine(directory, filename), JsonSerializer.Serialize(pack, PackageFiles.JsonOptions));
        }
        try
        {
            await WriteTextureManifest(root);
            string mods = Path.Combine(root, "mod-assets");
            string order = Path.Combine(mods, "order.json");
            string Portraits(string mod) => Path.Combine(mods, mod, "portrait-packs", "my-portraits");
            string Artwork(string mod) => Path.Combine(mods, mod, "gallery");
            var file = new ImageFile("image.png", 16, 16, 3);
            var avatar = new AuthoredPortrait("first", "头像", file, new(0, 0), new(.1, .1));
            var art = new SharedIllustration("first", "插画", file);
            var first = PortraitPack.Empty with { Portraits = [avatar, avatar with { Id = "unchanged" }] };
            var change = new PortraitOverride(first.Key("first"), new(0, .1), new(.2, .2)) { Image = file };
            var second = PortraitPack.Empty with { Portraits = [avatar with { Id = "second" }], Overrides = [change] };
            await Write(Portraits("z.first"), "portraits.json", first, 1);
            await Write(Portraits("a.second"), "portraits.json", second, 2);
            await Write(Artwork("z.first"), "illustrations.json", SharedIllustrationPack.Empty with { Images = [art] }, 3);
            await Write(Artwork("a.second"), "illustrations.json", SharedIllustrationPack.Empty with { Images = [art] }, 4);
            await File.WriteAllTextAsync(order, """["z.first","a.second"]""");
            var loaded = await TexturePackageFiles.LoadAsync(root);
            var effective = loaded.Portraits.Select(p => p.Image).Concat(loaded.SharedIllustrations.Assets);
            Assert.Equal(new byte[] { 2, 1, 2, 3, 4 }, effective.Select(a => ImageAssetFiles.LoadFile(root, a.File).Pixels[0]));
            Assert.Equal(first.Key("first"), loaded.Portraits[0].Image.Id);
            Assert.Equal(change.FaceAnchor, loaded.Portraits[0].FaceAnchor);
            string player = Path.Combine(root, "player");
            await Write(player, "portraits.json", PortraitPack.Empty with { Overrides = [change] }, 5);
            var personal = await TexturePackageFiles.LoadAsync(root, portraitPackRoot: player);
            Assert.Equal(Path.Combine(player, "image.png"), personal.ImageSources[personal.Portraits[0].Image.Path]);
            Assert.Equal(loaded.Portraits[1], personal.Portraits[1]);
            Assert.Equal(2, personal.SharedIllustrations.Assets.Length);

            await Write(player, "portraits.json", first, 5);
            await Assert.ThrowsAsync<InvalidDataException>(() => TexturePackageFiles.LoadAsync(root, portraitPackRoot: player));
            await Write(player, "illustrations.json", SharedIllustrationPack.Empty with { Images = [art] }, 5);
            var combined = await TexturePackageFiles.LoadAsync(root, sharedIllustrationRoot: player);
            var gallery = combined.Library.CreateIndex(combined.SharedIllustrations);
            Assert.Equal(3, gallery.Count);
            Assert.Equal("mod-assets/z.first/gallery/image.png", gallery["mod/z.first/first"].Path);
            Assert.Equal("mod-assets/a.second/gallery/image.png", gallery["mod/a.second/first"].Path);
            Assert.Equal(Path.Combine(player, "image.png"), combined.ImageSources[gallery["user/first"].Path]);
            var older = new SharedIllustrationPack(1, [art]);
            string legacy = Path.Combine(mods, "z.first", "treasure-illustrations");
            await Write(legacy, "illustrations.json", older, 6);
            var withLegacy = await TexturePackageFiles.LoadAsync(root, sharedIllustrationRoot: player);
            Assert.Contains(withLegacy.SharedIllustrations.Assets, a => a.Id == "user/treasure-illustrations/first");
            await Write(player, "illustrations.json", older, 5);
            await Assert.ThrowsAsync<InvalidDataException>(() => TexturePackageFiles.LoadAsync(root, sharedIllustrationRoot: player));

            foreach (string invalid in new[] { """["a.second","z.first"]""", """["z.first","z.first"]""", """["../player"]""" })
            {
                await File.WriteAllTextAsync(order, invalid);
                await Assert.ThrowsAsync<InvalidDataException>(() => TexturePackageFiles.LoadAsync(root));
            }
            await File.WriteAllTextAsync(order, """["z.first","a.second"]""");
            foreach (string invalid in new[] { "IMAGE.png", "../gallery/image.png", "image.png:stream", "a/../image.png" })
            {
                var altered = art with { Image = file with { Path = invalid } };
                await Write(Artwork("z.first"), "illustrations.json", SharedIllustrationPack.Empty with { Images = [altered] }, 3);
                await Assert.ThrowsAsync<InvalidDataException>(() => TexturePackageFiles.LoadAsync(root));
            }
            var aliased = avatar with { Image = file with { Path = "IMAGE.png" } };
            await Write(Portraits("z.first"), "portraits.json", first with { Portraits = [aliased] }, 1);
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => TexturePackageFiles.LoadAsync(root));
            Assert.Contains("portraits", error.Message);
        }
        finally { Directory.Delete(root, true); }
    }
}
