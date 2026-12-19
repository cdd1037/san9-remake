using System.Text.Json;
using San9.Application.Authoring;
using San9.Content.Images;
using San9.Content.Packages;

namespace San9.Application.Tests;

public sealed partial class TreasureDataEditorWorkspaceTests
{
    [Fact]
    public async Task ModIllustrationsCanBeSelectedAndRemainReadOnlyAfterImportingPlayerArtwork()
    {
        await Create();
        string mods = Path.Combine(_root, "textures", "mod-assets");
        string folder = Path.Combine(mods, "demo.art", "gallery");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(mods, "order.json"), """["demo.art"]""");
        var entry = new SharedIllustration("demo", "模组插画", new("demo.png", 8, 6, 4));
        const string key = "mod/demo.art/demo";
        byte[] source = JsonSerializer.SerializeToUtf8Bytes(SharedIllustrationPack.Empty with { Images = [entry] }, PackageFiles.JsonOptions);
        string manifest = Path.Combine(folder, "illustrations.json");
        await File.WriteAllBytesAsync(manifest, source);
        await File.WriteAllBytesAsync(Path.Combine(folder, "demo.png"), IllustrationPixels().Encode());

        string player = Path.Combine(UserRoot, "user-images");
        var workspace = await SharedDataEditorWorkspace.OpenAsync(Player, sharedIllustrationRoot: player);
        Assert.Contains((key, entry.Name), workspace.ImageChoices);
        Assert.False(workspace.HasChanges);
        var images = workspace.Illustrations!;
        Assert.Empty(images.Pack.Images);
        Assert.Equal(IllustrationPixels().Pixels, images.ReadImage(key).Pixels);
        workspace.SetTreasure(workspace.GetTreasure(901) with { ImageKey = key });
        var imported = images.Add("自建插画", IllustrationPixels());
        await workspace.SaveAsync();
        Assert.Equal(source, await File.ReadAllBytesAsync(manifest));
        Assert.Equal(imported.Image, Assert.Single((await SharedIllustrationPackFiles.LoadAsync(player)).Images).Image);
        var reopened = await SharedDataEditorWorkspace.OpenAsync(Player, sharedIllustrationRoot: player);
        Assert.Equal(key, reopened.GetTreasure(901).ImageKey);
        Assert.Equal([key, imported.Key], reopened.Illustrations!.Catalog.Assets.Select(a => a.Id));
    }
}
