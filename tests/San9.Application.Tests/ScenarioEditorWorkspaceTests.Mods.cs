using System.Text.Json.Nodes;
using San9.Application.Authoring;
using San9.Content.Mods;
using San9.Content.Packages;
using San9.Core.Domain;

namespace San9.Application.Tests;

public sealed partial class ScenarioEditorWorkspaceTests
{
    [Fact]
    public async Task LaterModWinsConflictsAndInvalidEditsNeverReplaceTheLastWorkingComposition()
    {
        await Create();
        var library = new ModLibrary(_storage.UserRoot);
        foreach (var (id, year) in new[] { ("first", 198), ("second", 199) })
        {
            var folder = Directory.CreateDirectory(Path.Combine(library.ModsRoot, id));
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "mod.json"),
                $$"""{"id":"{{id}}","formatVersion":1,"name":"{{id}}","version":"1"}""");
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "patches.json"),
                $$$"""{"scenario/scenario.json":[{"op":"patch","path":"","value":{"year":{{{year}}}}}]}""");
            Directory.CreateDirectory(Path.Combine(folder.FullName, "files"));
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "files", "music.ogg"), id);
        }
        var plan = library.Plan("test", new(["first", "second"]));
        var result = await library.ComposeAsync(_root, plan);
        Assert.Contains(result.Conflicts, conflict => conflict.Contains("music.ogg"));
        Assert.Contains(result.Conflicts, conflict => conflict.Contains("/year"));
        Assert.Equal("second", await File.ReadAllTextAsync(Path.Combine(result.ContentRoot, "music.ogg")));
        Assert.Equal(199, (await ScenarioContentFiles.LoadPreviewAsync(Path.Combine(result.ContentRoot, "scenario"))).Year);
        Assert.False(File.Exists(Path.Combine(_root, "music.ogg")));
        library.SaveProfile(plan);
        Assert.Equal(result.ContentRoot, (await library.ComposeAsync(_root, library.Resolve())).ContentRoot);

        await File.WriteAllTextAsync(Path.Combine(library.ModsRoot, "second", "patches.json"),
            """{"scenario/scenario.json":[{"op":"patch","path":"","value":{"month":14}}]}""");
        await Assert.ThrowsAsync<InvalidDataException>(() => library.ComposeAsync(_root, plan));
        await Assert.ThrowsAsync<InvalidDataException>(() => library.ComposeAsync(_root, library.Resolve()));
        Assert.Equal(199, (await ScenarioContentFiles.LoadPreviewAsync(Path.Combine(result.ContentRoot, "scenario"))).Year);
    }

    [Fact]
    public async Task UpgradeConvertsOldSidecarsOnlyInTheInstalledModAndLeavesFailedInputsRetryable()
    {
        await Create(TreasureScenario());
        string current = Path.Combine(_root, "shared", "definitions.json");
        string legacy = PlayerDefinitionFiles.PlayerPath(current);
        var rules = JsonNode.Parse(await File.ReadAllBytesAsync(current))!;
        rules["schemaVersion"] = -1;
        var library = new ModLibrary(_storage.UserRoot);
        byte[] invalid = await AuthoringTestStorage.WriteJsonAsync(legacy, rules);
        await Assert.ThrowsAsync<InvalidDataException>(() => library.UpgradeAsync(_root, _storage.UserRoot, "legacy"));
        Assert.Empty(library.Discover());
        Assert.Equal(invalid, await File.ReadAllBytesAsync(legacy));

        rules["schemaVersion"] = 13;
        rules["information"]!["treasures"]![0]!["name"] = "旧资料宝物";
        byte[] source = await AuthoringTestStorage.WriteJsonAsync(legacy, rules);
        await library.UpgradeAsync(_root, _storage.UserRoot, "legacy");
        var projection = await library.ComposeAsync(_root, library.Plan("play", new(["legacy"])));
        var effective = await ScenarioContentFiles.LoadAsync(Path.Combine(projection.ContentRoot, "scenario"));
        Assert.Equal("旧资料宝物", effective.Scenario.Information.Treasures[0].Name);
        Assert.Equal(source, await File.ReadAllBytesAsync(legacy));
        Assert.False(File.Exists(Player.PlayerPath(current)));
        Assert.Empty(Directory.EnumerateFiles(projection.ContentRoot, "*.player.json", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ModPublicationAndUpgradePreserveSharedEditsAndAuthoredScenarioWithoutChangingSource(bool upgrade)
    {
        await Create(TreasureScenario());
        const string id = "example.authored";
        var library = new ModLibrary(_storage.UserRoot);
        var plan = library.Resolve();
        string source = upgrade ? _storage.UserRoot : library.Workspace(plan.Profile);
        var player = new PlayerContentPaths(_root, source);
        var shared = await SharedDataEditorWorkspace.OpenAsync(player);
        var person = await shared.CreateOfficerAsync();
        shared.SetOfficer(person with { Surname = "陆", Name = "陆衡", War = 82, Biography = "自建人物" });
        shared.SetTreasure(shared.GetTreasure(7002) with { Name = "古籍" });
        var treasure = await shared.CreateTreasureAsync(7001);
        shared.SetTreasure(treasure with { Name = "新宝物" });
        await shared.SaveAsync();

        var scenario = await ScenarioEditorWorkspace.OpenAsync(player, ScenarioId);
        scenario.Update(scenario.Document with { Year = 197 });
        await scenario.SaveAsync();
        scenario.DeployOfficers([person.Id], 1, true);
        scenario.SetTreasurePlacement(treasure.Id, new OfficerTreasurePlacement(person.Id));
        var added = await scenario.SaveAsAsync("新剧本", "新简介", scenario.Preview.CategoryId);
        var edit = await ScenarioEditorWorkspace.OpenAsync(player, added.Id);
        edit.Update(edit.Document with { Year = 205 });
        await edit.SaveAsync();

        var inputs = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            .ToDictionary(file => file, File.ReadAllBytes);
        var installed = upgrade ? await library.UpgradeAsync(_root, source, id)
            : await library.PublishAsync(_root, plan, new(id, "自制剧本和共享资料", "1.0.0"));
        Assert.Equal(id, installed.Manifest.Id);
        Assert.True(File.Exists(Path.Combine(installed.Directory, "patches.json")));
        var enabled = library.Plan("play", new([id]));
        Assert.Equal(id, Assert.Single(enabled.Gameplay).Manifest.Id);
        string projection = (await library.ComposeAsync(_root, enabled)).ContentRoot;
        var catalog = await ContentCatalogFiles.LoadBaseAsync(projection);
        Assert.Equal(2, catalog.Scenarios.Length);
        var original = await ScenarioContentFiles.LoadAsync(PackageFiles.Resolve(projection, catalog.RequireScenario(ScenarioId).Package));
        Assert.Equal(197, original.Scenario.Year);
        Assert.Equal("古籍", original.Scenario.Information.Treasures.Single(t => t.Id == 7002).Name);
        var custom = await ScenarioContentFiles.LoadAsync(PackageFiles.Resolve(projection, catalog.RequireScenario(added.Id).Package));
        Assert.Equal("新剧本", custom.Preview!.Title);
        Assert.Equal(205, custom.Preview.Year);
        int officerId = ModPatches.StableId($"{id}:officer.{person.Id}");
        int treasureId = ModPatches.StableId($"{id}:treasure.{treasure.Id}");
        Assert.Equal("新宝物", custom.Scenario.Information.Treasures.Single(t => t.Id == treasureId).Name);
        var world = GameSession.Start(custom.Scenario, 123).Snapshot;
        Assert.Equal(205, world.Clock.Year);
        Assert.Equal(82, world.Officers.Single(o => o.Id == officerId).BaseAbilities.War);
        Assert.Equal(officerId, world.Treasures.Single(t => t.Id == treasureId).HolderId);
        foreach (var (file, bytes) in inputs) Assert.Equal(bytes, await File.ReadAllBytesAsync(file));
        Assert.Single((await ContentCatalogFiles.LoadBaseAsync(_root)).Scenarios);
    }
}
