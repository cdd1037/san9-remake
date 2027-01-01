using System.Text.Json.Nodes;
using San9.Application.Authoring;
using San9.Content.Images;
using San9.Content.Mods;
using San9.Content.Packages;
using San9.Core.Domain;

namespace San9.Application.Tests;

public sealed class ScenarioModEditorTests : ScenarioEditorFixture
{
    [Fact]
    public async Task DerivedDocumentsUseTheSameModSnapshotAndRemainIndependentlyPatchable()
    {
        await Create();
        var library = new ModLibrary(_storage.UserRoot);
        foreach (string id in new[] { "maps", "edit" })
            await AuthoringTestStorage.WriteJsonAsync(Path.Combine(library.ModsRoot, id, "mod.json"), new ModManifest(id, id, "1"));
        string patch = Path.Combine(library.ModsRoot, "maps", "patches.json");
        var original = new JsonObject { ["x"] = 1, ["y"] = 2 };
        var source = new JsonObject { ["x"] = 3, ["y"] = 2 };
        var target = new JsonObject { ["x"] = 3, ["y"] = 4, ["z"] = 7 };
        await AuthoringTestStorage.WriteJsonAsync(Path.Combine(_root, "base.json"), original);
        await AuthoringTestStorage.WriteJsonAsync(patch, new JsonObject
        {
            ["new.json"] = ModPatches.Variant("base.json", source, target),
            ["base.json"] = ModPatches.Diff(original, source)
        });
        await File.WriteAllTextAsync(Path.Combine(library.ModsRoot, "edit", "patches.json"), """
            {
              "new.json":[{"op":"replace","path":"/y","value":5}],
              "base.json":[{"op":"replace","path":"/x","value":6}]
            }
            """);
        var plan = library.Plan("play", new(["maps", "edit"]));
        foreach (bool validate in new[] { true, false })
        {
            using var active = await library.ComposeAsync(_root, plan, validate: validate);
            Task<Dictionary<string, int>> Read(string file) =>
                PackageFiles.ReadAsync<Dictionary<string, int>>(Path.Combine(active.ContentRoot, file), default);
            Assert.Equal(new Dictionary<string, int> { ["x"] = 3, ["y"] = 5, ["z"] = 7 }, await Read("new.json"));
            Assert.Equal(new Dictionary<string, int> { ["x"] = 6, ["y"] = 2 }, await Read("base.json"));
            if (validate) Assert.Contains(active.Conflicts, c => c.Contains("new.json/y"));
        }
        foreach (var invalid in new[]
        {
            """{"new.json":{"from":"../base.json","operations":[]}}""",
            """{"base.json":{"from":"catalog.json","operations":[]}}""",
            """{"new.json":{"from":"missing.json","operations":[]}}""",
            """{"a.json":{"from":"base.json","operations":[]},"b.json":{"from":"a.json","operations":[]}}""",
            """{"BASE.json":{"from":"base.json","operations":[]}}"""
        })
        {
            await File.WriteAllTextAsync(patch, invalid);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                library.ComposeAsync(_root, library.Plan("play", new(["maps"])), validate: false));
        }
    }

    [Fact]
    public async Task DataPatchesResolveTypedParametersInCheckedAndLazyCompositions()
    {
        await Create();
        var library = new ModLibrary(_storage.UserRoot);
        string mod = Path.Combine(library.ModsRoot, "calendar");
        await AuthoringTestStorage.WriteJsonAsync(Path.Combine(mod, "mod.json"), new ModManifest("calendar", "年代", "1"));
        await File.WriteAllTextAsync(Path.Combine(mod, "settings.schema.json"),
            """{"year":{"label":"年份","type":"int","min":190,"max":210,"default":198}}""");
        string path = Path.Combine(mod, "patches.json");
        await File.WriteAllTextAsync(path,
            """{"scenario/scenario.json":[{"op":"patch","path":"","value":{"year":{"$setting":"year"}}}]}""");
        var profile = new ModProfile(["calendar"]);
        var original = library.Plan("play", profile);
        using var baseline = await library.ComposeAsync(_root, original);
        Assert.Equal(198, (await ScenarioContentFiles.LoadPreviewAsync(Path.Combine(baseline.ContentRoot, "scenario"))).Year);
        profile.Settings["calendar"] = new() { ["year"] = System.Text.Json.JsonSerializer.SerializeToElement(205) };
        var changed = library.Plan("play", profile);
        Assert.NotEqual(original.ContentHash, changed.ContentHash);
        Assert.NotEqual(original.Fingerprints["calendar"], changed.Fingerprints["calendar"]);
        library.SaveProfile(changed);
        using var active = await library.ComposeAsync(_root, library.Resolve(), validate: false);
        Assert.Equal(205, (await ScenarioContentFiles.LoadAsync(Path.Combine(active.ContentRoot, "scenario"))).Scenario.Year);
        Assert.Equal(190, (await ScenarioContentFiles.LoadAsync(Package)).Scenario.Year);
        await File.WriteAllTextAsync(path,
            """{"scenario/scenario.json":[{"op":"replace","path":"/year","value":{"$setting":"missing"}}]}""");
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => library.ComposeAsync(_root, library.Resolve()));
        Assert.Contains("missing", error.Message);
    }

    [Fact]
    public async Task RuntimeReadsAssetsInPlaceAndKeepsWorkspaceEditsAboveModChanges()
    {
        await Create();
        var library = new ModLibrary(_storage.UserRoot);
        string mod = Path.Combine(library.ModsRoot, "changes");
        Directory.CreateDirectory(Path.Combine(mod, "files"));
        await AuthoringTestStorage.WriteJsonAsync(Path.Combine(mod, "mod.json"), new ModManifest("changes", "修改", "1"));
        await File.WriteAllTextAsync(Path.Combine(mod, "patches.json"),
            """{"scenario/scenario.json":[{"op":"patch","path":"","value":{"year":198}}]}""");
        await File.WriteAllBytesAsync(Path.Combine(_root, "base.png"), new PngImage(1, 1, 3, [1, 2, 3]).Encode());
        await File.WriteAllTextAsync(Path.Combine(_root, "music.ogg"), "invalid base");
        await File.WriteAllTextAsync(Path.Combine(mod, "files", "music.ogg"), "OggS12345678");
        await AuthoringTestStorage.WriteJsonAsync(Path.Combine(_root, AudioCatalog.MusicPath),
            new AudioCatalog(AudioCatalog.CurrentSchemaVersion, ["music.ogg"]));
        await File.WriteAllTextAsync(Path.Combine(_root, "old.player.json"), "{}");
        await File.WriteAllTextAsync(Path.Combine(_root, "excluded.txt"), "private");
        var plan = library.Plan("play", new(["changes"]));
        using var first = await library.ComposeAsync(_root, plan, validate: false);
        string root = first.ContentRoot;
        Assert.False(Directory.Exists(root));
        Assert.False(Directory.Exists(Path.Combine(_storage.UserRoot, "mod-cache")));
        Assert.Equal(Path.Combine(mod, "files", "music.ogg"), PackageFiles.ResolveRead(root, "music.ogg"));
        Assert.Equal(198, (await ScenarioContentFiles.LoadPreviewAsync(Path.Combine(root, "scenario"))).Year);
        Assert.False(File.Exists(PackageFiles.ResolveRead(root, "old.player.json")));
        Assert.False(File.Exists(PackageFiles.ResolveRead(root, "excluded.txt")));
        Assert.Throws<InvalidDataException>(() => PackageFiles.ResolveRead(root, "../base.png"));
        Assert.Equal(Path.Combine(_root, "base.png"), PackageFiles.ResolveRead(root, "base.png"));
        Assert.Equal(new byte[] { 1, 2, 3 }, ImageAssetFiles.LoadFile(root, new("base.png", 1, 1, 3)).Pixels);
        Assert.Contains("music.ogg", AudioCatalogFiles.Load(root));
        Assert.Equal("invalid base", await File.ReadAllTextAsync(Path.Combine(_root, "music.ogg")));

        using (var check = await library.ComposeAsync(_root, plan))
            Assert.Empty(check.Conflicts);
        string package = Path.Combine(root, "scenario");
        var player = new PlayerContentPaths(root, library.Workspace(plan.Profile));
        var editor = await ScenarioEditorWorkspace.OpenAsync(player, ScenarioId);
        Assert.Equal(198, editor.Document.Year);
        editor.Update(editor.Document with { Year = 205 });
        await editor.SaveAsync();
        Assert.Equal(205, (await ScenarioContentFiles.LoadAsync(package, player: player)).Scenario.Year);
        Assert.Equal(198, (await ScenarioContentFiles.LoadAsync(package)).Scenario.Year);
        Assert.Equal(190, (await ScenarioContentFiles.LoadAsync(Package)).Scenario.Year);
        var published = await library.PublishAsync(_root, plan, new("draft", "另存", "1"));
        Assert.Equal("changes", Assert.Single(published.Manifest.Dependencies));
        using var combined = await library.ComposeAsync(_root, library.Plan("other", new(["draft"])));
        Assert.Equal(205, (await ScenarioContentFiles.LoadPreviewAsync(Path.Combine(combined.ContentRoot, "scenario"))).Year);
        first.Dispose();
        Assert.False(File.Exists(PackageFiles.ResolveRead(root, "base.png")));
        Assert.True(File.Exists(PackageFiles.ResolveRead(combined.ContentRoot, "base.png")));
    }

    [Fact]
    public async Task RuntimeDefersUnusedPatchesAndScenarioValidationUntilNeeded()
    {
        await Create();
        var library = new ModLibrary(_storage.UserRoot);
        string mod = Path.Combine(library.ModsRoot, "lazy");
        await AuthoringTestStorage.WriteJsonAsync(Path.Combine(mod, "mod.json"), new ModManifest("lazy", "测试", "1"));
        await File.WriteAllTextAsync(Path.Combine(mod, "patches.json"),
            """{"shared/definitions.json":[{"op":"remove","path":"/not-a-field"}]}""");
        var plan = library.Plan("play", new(["lazy"]));
        using var active = await library.ComposeAsync(_root, plan, validate: false);
        string package = Path.Combine(active.ContentRoot, "scenario");
        Assert.Equal(190, (await ScenarioContentFiles.LoadPreviewAsync(package)).Year);
        await Assert.ThrowsAsync<InvalidDataException>(() => ScenarioContentFiles.LoadScenarioAsync(package));
        await Assert.ThrowsAsync<InvalidDataException>(() => library.ComposeAsync(_root, plan));
        Assert.False(Directory.Exists(Path.Combine(_storage.UserRoot, "mod-cache")));

        // A broken edit to one scenario must not fail the whole profile on startup.
        await File.WriteAllTextAsync(Path.Combine(mod, "patches.json"),
            """{"scenario/scenario.json":[{"op":"remove","path":"/not-a-field"}]}""");
        var selected = library.PrepareSave("play", new(["lazy"]));
        library.SaveProfile(selected);
        using var reloaded = await library.ComposeAsync(_root, library.Resolve(), validate: false);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ScenarioContentFiles.LoadPreviewAsync(Path.Combine(reloaded.ContentRoot, "scenario")));
        await Assert.ThrowsAsync<InvalidDataException>(() => library.ComposeAsync(_root, library.Resolve()));
    }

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
        using var result = await library.ComposeAsync(_root, plan);
        Assert.Contains(result.Conflicts, conflict => conflict.Contains("music.ogg"));
        Assert.Contains(result.Conflicts, conflict => conflict.Contains("/year"));
        Assert.Equal("second", await File.ReadAllTextAsync(PackageFiles.ResolveRead(result.ContentRoot, "music.ogg")));
        Assert.Equal(199, (await ScenarioContentFiles.LoadPreviewAsync(Path.Combine(result.ContentRoot, "scenario"))).Year);
        Assert.False(File.Exists(Path.Combine(_root, "music.ogg")));
        library.SaveProfile(plan);
        using var running = await library.ComposeAsync(_root, library.Resolve(), validate: false);
        Assert.Equal(199, (await ScenarioContentFiles.LoadPreviewAsync(Path.Combine(running.ContentRoot, "scenario"))).Year);

        await File.WriteAllTextAsync(Path.Combine(library.ModsRoot, "second", "patches.json"),
            """{"scenario/scenario.json":[{"op":"patch","path":"","value":{"month":14}}]}""");
        await Assert.ThrowsAsync<InvalidDataException>(() => library.ComposeAsync(_root, plan));
        await Assert.ThrowsAsync<InvalidDataException>(() => library.ComposeAsync(_root, library.Resolve()));
        Assert.Equal(199, (await ScenarioContentFiles.LoadPreviewAsync(Path.Combine(result.ContentRoot, "scenario"))).Year);
    }

    [Fact]
    public async Task PublicationOnlyIncludesRegisteredPortraitsAndActiveEditorDocuments()
    {
        await Create();
        var library = new ModLibrary(_storage.UserRoot);
        var plan = library.Resolve();
        var player = new PlayerContentPaths(_root, library.Workspace(plan.Profile));
        using var editor = await PortraitEditorWorkspace.OpenAsync(player.Portraits, []);
        editor.Add("风", new(32, 32, 3, new byte[32 * 32 * 3]));
        editor.Save();
        string image = Assert.Single(editor.Pack.Portraits).Image.Path;
        await File.WriteAllTextAsync(Path.Combine(player.Portraits, "notes.json"), "{}");
        await File.WriteAllTextAsync(Path.Combine(player.Portraits, "unused.png"), "unused");
        await AuthoringTestStorage.WriteJsonAsync(player.PlayerPath(Path.Combine(_root, "unrelated.json")), new { Private = true });
        using (File.Open(Path.Combine(library.Workspace(plan.Profile), "content-edits.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            await Assert.ThrowsAsync<IOException>(() => library.PublishAsync(_root, plan, new("art", "头像", "1")));
        var mod = await library.PublishAsync(_root, plan, new("art", "头像", "1"));
        string root = Path.Combine(mod.Directory, "files", "shared", "textures", "mod-assets", "art", "portrait-packs", "my-portraits");
        Assert.Equivalent(new[] { "portraits.json", image }, Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/')), strict: true);
        Assert.False(File.Exists(Path.Combine(mod.Directory, "patches.json")));
    }

    [Fact]
    public async Task ModPublicationPreservesSharedEditsAndAuthoredScenarioWithoutChangingSource()
    {
        await Create(TreasureScenario());
        const string id = "example.authored";
        var library = new ModLibrary(_storage.UserRoot);
        var plan = library.Resolve();
        string source = library.Workspace(plan.Profile);
        var player = new PlayerContentPaths(_root, source);
        var shared = await SharedDataEditorWorkspace.OpenAsync(player);
        var person = await shared.CreateOfficerAsync();
        shared.SetOfficer(person with { Surname = "陆", Name = "陆衡", War = 82, Biography = "自建人物" });
        shared.SetTreasure(shared.GetTreasure(7002) with { Name = "古籍" });
        var treasure = await shared.CreateTreasureAsync(7001);
        shared.SetTreasure(treasure with { Name = "新宝物" });
        await shared.SaveAsync();

        Assert.False(Directory.Exists(player.Gallery));
        Assert.False(Directory.Exists(Path.GetDirectoryName(player.PlayerPath(Path.Combine(Package, "content.json")))));
        var scenario = await ScenarioEditorWorkspace.OpenAsync(player, ScenarioId);
        scenario.Update(scenario.Document with { Year = 197, Month = 2 });
        await scenario.SaveAsync();
        scenario.Update(scenario.Document with { Month = 1 });
        scenario.DeployOfficers([person.Id], 1, true);
        scenario.SetTreasurePlacement(treasure.Id, new OfficerTreasurePlacement(person.Id));
        var added = await scenario.SaveAsAsync("新剧本", "新简介", scenario.Preview.CategoryId);
        var edit = await ScenarioEditorWorkspace.OpenAsync(player, added.Id);
        edit.Update(edit.Document with { Year = 205 });
        await edit.SaveAsync();

        var inputs = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            .ToDictionary(file => file, File.ReadAllBytes);
        var installed = await library.PublishAsync(_root, plan, new(id, "自制剧本和共享资料", "1.0.0"));
        Assert.Equal(id, installed.Manifest.Id);
        string path = $"mod-scenarios/{added.Id}/scenario.json";
        var changes = JsonNode.Parse(await File.ReadAllBytesAsync(Path.Combine(installed.Directory, "patches.json")))!;
        Assert.Equal("scenario/scenario.json", changes[path]!["from"]!.GetValue<string>());
        Assert.False(File.Exists(Path.Combine(installed.Directory, "files", path)));
        var enabled = library.Plan("play", new([id]));
        Assert.Equal(id, Assert.Single(enabled.Gameplay).Manifest.Id);
        using var composition = await library.ComposeAsync(_root, enabled);
        string projection = composition.ContentRoot;
        var catalog = await ContentCatalogFiles.LoadBaseAsync(projection);
        Assert.Equal(2, catalog.Scenarios.Length);
        var original = await ScenarioContentFiles.LoadAsync(PackageFiles.Resolve(projection, catalog.RequireScenario(ScenarioId).Package));
        Assert.Equal(197, original.Scenario.Year);
        Assert.Equal(2, original.Scenario.Month);
        Assert.Equal("古籍", original.Scenario.Information.Treasures.Single(t => t.Id == 7002).Name);
        var custom = await ScenarioContentFiles.LoadAsync(PackageFiles.Resolve(projection, catalog.RequireScenario(added.Id).Package));
        Assert.Equal("新剧本", custom.Preview!.Title);
        Assert.Equal(205, custom.Preview.Year);
        Assert.Equal(1, custom.Preview.Month);
        Assert.Equal(1, custom.Scenario.Month);
        int officerId = ModPatches.StableId($"{id}:officer.{person.Id}");
        int treasureId = ModPatches.StableId($"{id}:treasure.{treasure.Id}");
        Assert.Equal("新宝物", custom.Scenario.Information.Treasures.Single(t => t.Id == treasureId).Name);
        var world = GameSession.Start(custom.Scenario, 123).Snapshot;
        Assert.Equal(205, world.Clock.Year);
        Assert.Equal(82, world.Officers.Single(o => o.Id == officerId).BaseAbilities.War);
        Assert.Equal(officerId, world.Treasures.Single(t => t.Id == treasureId).HolderId);
        var target = new PlayerContentPaths(projection, library.Workspace("play"));
        var editor = await SharedDataEditorWorkspace.OpenAsync(target);
        int number = editor.Numbers.Officer(officerId);
        Assert.InRange(number, 0, San9.Content.Authoring.CatalogIdentity.ModIdStart - 1);
        Assert.Contains(id, editor.Numbers.Tooltip(DefinitionKind.Officer, officerId));
        var row = Assert.Single(editor.DirectoryEntries(), e => e.Page == "武将" && e.Id == officerId);
        Assert.True(row.Matches([$"#{number}"]));
        Assert.False(row.Matches([$"#{officerId}"]));
        var table = editor.OfficerBatchFields().First().Table([officerId]);
        Assert.Contains($"\n{number}\t陆衡\t", table.Template);
        table.Preview($"ID\t武力\n{number}\t86").Apply();
        Assert.Equal(86, editor.GetOfficer(officerId).War);
        var placed = await ScenarioEditorWorkspace.OpenAsync(target, added.Id);
        Assert.Equal(number, placed.Numbers.Officer(officerId));
        Assert.Equal(editor.Numbers.Get(DefinitionKind.Treasure, treasureId),
            Assert.Single(placed.DirectoryEntries(), e => e.Page == "宝物" && e.Id == treasureId).Number);
        var local = await editor.CreateOfficerAsync();
        Assert.Equal(number + 1, local.Id);
        var item = await editor.CreateTreasureAsync();
        Assert.Equal(editor.Numbers.Get(DefinitionKind.Treasure, treasureId) + 1, item.Id);
        await editor.SaveAsync();
        var reopened = await SharedDataEditorWorkspace.OpenAsync(target);
        Assert.Equal(number, reopened.Numbers.Officer(officerId));
        Assert.Equal(86, reopened.GetOfficer(officerId).War);
        Assert.Equal(local.Id, reopened.Numbers.Officer(local.Id));
        foreach (var (file, bytes) in inputs) Assert.Equal(bytes, await File.ReadAllBytesAsync(file));
        Assert.Single((await ContentCatalogFiles.LoadBaseAsync(_root)).Scenarios);
    }

    [Fact]
    public async Task PublishedCopyUsesTheDependencyBeforePreviewRefreshAndFallsBackPerFile()
    {
        await Create();
        var library = new ModLibrary(_storage.UserRoot);
        string mod = Path.Combine(library.ModsRoot, "calendar");
        await AuthoringTestStorage.WriteJsonAsync(Path.Combine(mod, "mod.json"), new ModManifest("calendar", "年代", "1"));
        // The dependency's stale city list is rebuilt for display. Removing each stale entry
        // from the actual manifest would cost more than publishing the whole new manifest.
        var stale = new JsonObject();
        for (int i = 10; i < 40; i++) stale[i.ToString()] = "color-1";
        var changes = new JsonObject
        {
            ["scenario/content.json"] = new JsonArray(new JsonObject
                { ["op"] = "patch", ["path"] = "/preview/cityColors", ["value"] = stale }),
            ["scenario/scenario.json"] = JsonNode.Parse("""[{"op":"patch","path":"","value":{"year":198}}]""")
        };
        await AuthoringTestStorage.WriteJsonAsync(Path.Combine(mod, "patches.json"), changes);
        var plan = library.Plan("author", new(["calendar"]));
        using var source = await library.ComposeAsync(_root, plan);
        var player = new PlayerContentPaths(source.ContentRoot, library.Workspace(plan.Profile));
        var editor = await ScenarioEditorWorkspace.OpenAsync(player, ScenarioId);
        var added = await editor.SaveAsAsync("副本", "简介", editor.Preview.CategoryId);
        var published = await library.PublishAsync(_root, plan, new("story", "剧本", "1"));
        var patches = JsonNode.Parse(await File.ReadAllBytesAsync(Path.Combine(published.Directory, "patches.json")))!;
        string path = $"mod-scenarios/{added.Id}";
        Assert.Null(patches[path + "/content.json"]);
        Assert.True(File.Exists(Path.Combine(published.Directory, "files", path, "content.json")));
        Assert.Equal("scenario/scenario.json", patches[path + "/scenario.json"]!["from"]!.GetValue<string>());

        changes["scenario/scenario.json"]![0]!["value"]!["year"] = 202;
        await AuthoringTestStorage.WriteJsonAsync(Path.Combine(mod, "patches.json"), changes);
        using var result = await library.ComposeAsync(_root, library.Plan("play", new(["story"])));
        var loaded = await ScenarioContentFiles.LoadAsync(PackageFiles.Resolve(result.ContentRoot, path));
        Assert.Equal(202, loaded.Scenario.Year);
        Assert.Equal(202, loaded.Preview!.Year);
    }

    [Fact]
    public async Task RepeatedCopiesUseTheOriginalPackageAndLegacyCopiesStayComplete()
    {
        await Create();
        var library = new ModLibrary(_storage.UserRoot);
        var plan = library.Resolve();
        var player = new PlayerContentPaths(_root, library.Workspace(plan.Profile));
        var editor = await ScenarioEditorWorkspace.OpenAsync(player, ScenarioId);
        var first = await editor.SaveAsAsync("副本", "首次另存", editor.Preview.CategoryId);
        var copy = await ScenarioEditorWorkspace.OpenAsync(player, first.Id);
        copy.Update(copy.Document with { Year = 201 });
        var second = await copy.SaveAsAsync("再复制", "再次另存", first.CategoryId);

        // Simulate an older index entry. The second copy must already be independent of the first.
        var index = JsonNode.Parse(await File.ReadAllBytesAsync(player.ScenarioIndex))!.AsArray();
        Assert.True(index[0]!.AsObject().Remove("sourceScenarioId"));
        await AuthoringTestStorage.WriteJsonAsync(player.ScenarioIndex, index);
        string manifest = player.OwnedPath(PackageFiles.Resolve(_root, index[0]!["package"]!.GetValue<string>() + "/content.json"));
        var legacyManifest = JsonNode.Parse(await File.ReadAllBytesAsync(manifest))!;
        Assert.True(legacyManifest["preview"]!.AsObject().Remove("keepCategory"));
        await AuthoringTestStorage.WriteJsonAsync(manifest, legacyManifest);
        var draft = await ContentCatalogFiles.LoadAsync(_root, player: player);
        var previews = await ContentCatalogFiles.LoadPreviewsAsync(_root, draft, player: player);
        Assert.Equal(["historical", "expansion", "historical"], previews.Select(p => p.CategoryId));
        var mod = await library.PublishAsync(_root, plan, new("copies", "副本", "1"));
        var patches = JsonNode.Parse(await File.ReadAllBytesAsync(Path.Combine(mod.Directory, "patches.json")))!;
        Assert.DoesNotContain("sourceScenarioId", patches.ToJsonString());
        foreach (string file in new[] { "scenario.json", "content.json" })
        {
            string legacy = $"mod-scenarios/{first.Id}/{file}";
            Assert.Null(patches[legacy]);
            Assert.True(File.Exists(Path.Combine(mod.Directory, "files", legacy)));
            string derived = $"mod-scenarios/{second.Id}/{file}";
            Assert.Equal("scenario/" + file, patches[derived]!["from"]!.GetValue<string>());
            Assert.False(File.Exists(Path.Combine(mod.Directory, "files", derived)));
        }
        var play = library.Plan("play", new(["copies"]));
        foreach (bool validate in new[] { true, false })
        {
            using var result = await library.ComposeAsync(_root, play, validate: validate);
            var catalog = await ContentCatalogFiles.LoadBaseAsync(result.ContentRoot);
            var published = await ContentCatalogFiles.LoadPreviewsAsync(result.ContentRoot, catalog);
            Assert.Equal(previews.Select(p => (p.Id, p.CategoryId)), published.Select(p => (p.Id, p.CategoryId)));
            var loaded = await ScenarioContentFiles.LoadAsync(PackageFiles.Resolve(result.ContentRoot, $"mod-scenarios/{second.Id}"));
            Assert.Equal(201, loaded.Scenario.Year);
            Assert.Equal(201, loaded.Preview!.Year);
            Assert.Equal(second.Title, loaded.Preview.Title);
        }
    }
}
