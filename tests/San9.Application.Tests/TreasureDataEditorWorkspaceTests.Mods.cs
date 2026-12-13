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
        string folder = Path.Combine(mods, "demo.art", "treasure-illustrations");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(mods, "order.json"), """["demo.art"]""");
        var entry = new TreasureIllustration("demo", "模组插画", new("demo.png", 8, 6, 4));
        byte[] source = JsonSerializer.SerializeToUtf8Bytes(TreasureIllustrationPack.Empty with { Images = [entry] }, PackageFiles.JsonOptions);
        string manifest = Path.Combine(folder, "illustrations.json");
        await File.WriteAllBytesAsync(manifest, source);
        await File.WriteAllBytesAsync(Path.Combine(folder, "demo.png"), IllustrationPixels().Encode());

        string player = Path.Combine(UserRoot, "user-images");
        var workspace = await SharedDataEditorWorkspace.OpenAsync(Player, treasureIllustrationRoot: player);
        Assert.Contains((entry.Key, entry.Name), workspace.TreasureImageChoices);
        Assert.False(workspace.HasChanges);
        var images = workspace.Illustrations!;
        Assert.Empty(images.Pack.Images);
        Assert.Equal(IllustrationPixels().Pixels, images.ReadImage(entry.Key).Pixels);
        workspace.SetTreasure(workspace.GetTreasure(901) with { ImageKey = entry.Key });
        var imported = images.Add("自建插画", IllustrationPixels());
        await workspace.SaveAsync();
        Assert.Equal(source, await File.ReadAllBytesAsync(manifest));
        Assert.Equal(imported, Assert.Single((await TreasureIllustrationPackFiles.LoadAsync(player)).Images));
        var reopened = await SharedDataEditorWorkspace.OpenAsync(Player, treasureIllustrationRoot: player);
        Assert.Equal(entry.Key, reopened.GetTreasure(901).ImageKey);
        Assert.Equal([entry.Key, imported.Key], reopened.Illustrations!.Catalog.Assets.Select(a => a.Id));
    }
}
