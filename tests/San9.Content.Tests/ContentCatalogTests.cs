using System.Text.Json;
using San9.Content.Interface;
using San9.Content.Packages;

namespace San9.Content.Tests;

public sealed class ContentCatalogTests
{
    [Theory]
    [InlineData("shared/music.wav", "start")]
    [InlineData("shared/missing.wav", "start")]
    [InlineData("shared/music.png", "start")]
    [InlineData("../music.wav", "start")]
    [InlineData("shared/music.wav", "missing")]
    public void OpeningAudioRequiresSupportedReferencesAndBothRolesInsideThePackage(string musicPath, string startRole)
    {
        string root = Path.Combine(Path.GetTempPath(), "san9-opening-audio-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "shared"));
        try
        {
            File.WriteAllBytes(Path.Combine(root, "shared", "music.wav"), [0]);
            File.WriteAllBytes(Path.Combine(root, "shared", "music.png"), [0]);
            var audio = new OpeningAudioDefinition("setup", startRole, new() { ["setup"] = musicPath, ["start"] = "shared/music.wav" });
            if (musicPath is "shared/music.wav" or "shared/missing.wav" && startRole == "start") audio.Validate(root);
            else Assert.Throws<InvalidDataException>(() => audio.Validate(root));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task CatalogReadsManifestPreviewsWithoutOpeningAnyWorld()
    {
        string root = Path.Combine(Path.GetTempPath(), "san9-catalog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var entries = Enumerable.Range(0, 20).Select(i => new ScenarioCatalogEntry($"custom-{i}", $"scenarios/custom/{i}")).ToArray();
            var catalog = new ContentCatalog(ContentCatalog.CurrentSchemaVersion, "shared/textures", "shared/opening.json", entries)
                { OfficerFlags = "shared/officer-flags.json", Definitions = "shared/definitions.json", OfficerDefaults = "shared/officer-defaults.json" };
            await File.WriteAllTextAsync(Path.Combine(root, "catalog.json"), JsonSerializer.Serialize(catalog, PackageFiles.JsonOptions));
            Directory.CreateDirectory(Path.Combine(root, "shared"));
            var flags = new San9.Content.Authoring.OfficerFlagCatalog(1, new() { ["司"] = 66 }, [66]);
            await File.WriteAllTextAsync(Path.Combine(root, "shared", "officer-flags.json"), JsonSerializer.Serialize(flags, PackageFiles.JsonOptions));
            foreach (var entry in entries)
            {
                string package = PackageFiles.Resolve(root, entry.Package);
                Directory.CreateDirectory(package);
                var preview = new ScenarioPreviewEntry(entry.Id, "custom-category", 281, 1, "自制剧本", "简介", []);
                var manifest = new ScenarioContentManifest(ScenarioContent.CurrentSchemaVersion, new("textures"),
                    "map.json", "scenario.json", "text.json", ["messages.json"], "illustrations.json")
                    { Preview = preview, SharedMessages = "missing-library.json" };
                // None of the world dependencies exist. Preview browsing must only read this entry file.
                await File.WriteAllTextAsync(Path.Combine(package, "content.json"), JsonSerializer.Serialize(manifest, PackageFiles.JsonOptions));
            }
            var loaded = await ContentCatalogFiles.LoadAsync(root);
            Assert.Equal(66, (await ContentCatalogFiles.LoadOfficerFlagsAsync(root, loaded)).Resolve("司马"));
            Assert.Equal(entries[0].Package, loaded.RequireScenario("custom-0").Package);
            Assert.Throws<InvalidDataException>(() => loaded.RequireScenario("190"));
            File.Delete(PackageFiles.Resolve(root, loaded.OfficerFlags));
            await Assert.ThrowsAsync<FileNotFoundException>(() => ContentCatalogFiles.LoadOfficerFlagsAsync(root, loaded));
            var previews = await ContentCatalogFiles.LoadPreviewsAsync(root, loaded);
            Assert.Equal(20, previews.Length);
            Assert.All(previews, p => Assert.Equal("custom-category", p.CategoryId));

            string firstPackage = PackageFiles.Resolve(root, entries[0].Package);
            await ScenarioContentFiles.WritePreviewAsync(firstPackage, previews[0] with { Id = "other" });
            await Assert.ThrowsAsync<InvalidDataException>(() => ContentCatalogFiles.LoadPreviewsAsync(root, loaded));
            var player = new PlayerContentPaths(root, root + "-player");
            var selection = new ScenarioSelectionPresentation("选择", "提示", "返回", [], null!, null!, null!, "", null!, null!, [],
                [new("custom-category", "自制", "提示", new(0, 0)), new("empty", "空", "提示", new(1, 0))], []);
            await ScenarioContentFiles.WritePreviewAsync(PackageFiles.Resolve(root, entries[1].Package), previews[1] with { Month = 13 });
            var warnings = new List<string>();
            var available = await ContentCatalogFiles.LoadSelectionAsync(player, selection, warnings.Add, default);
            Assert.Equal("custom-category", Assert.Single(available.Categories).Id);
            Assert.Equal(entries.Skip(2).Select(e => e.Id), available.Entries.Select(e => e.Id));
            Assert.Equal(2, warnings.Count);
            Assert.Contains("custom-0", warnings[0]);
            Assert.Contains("custom-1", warnings[1]);
        }
        finally { Directory.Delete(root, true); }
    }
}
