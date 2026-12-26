using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using San9.Application.Authoring;
using San9.Content.Maps;
using San9.Content.Images;
using San9.Content.Packages;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;

namespace San9.Application.Tests;

public sealed partial class MilitarySessionTests
{
    [Fact]
    public async Task CompleteDataChecksMapOwnedPositionsUnknownFieldsAndDuplicateKeysBeforeReplacingTheDraft()
    {
        using var storage = new AuthoringTestStorage();
        var source = ReinforcementFixture();
        await CreateMapEditor(storage.Player, source);
        var editor = await ScenarioEditorWorkspace.OpenAsync(storage.Player, source.ScenarioId);
        string text = editor.ExportJson();
        editor.ApplyJson(text);
        editor.RestoreOpened();
        Assert.False(editor.History.CanUndo);
        var document = JsonNode.Parse(text)!;
        var first = document["settlements"]![0]!.AsObject();
        first["x"] = 1;
        Assert.Contains("地图编辑器", Assert.Throws<InvalidDataException>(() => editor.ApplyJson(document.ToJsonString())).Message);
        first.Remove("x");
        first["invalidField"] = true;
        Assert.Contains("invalidField", Assert.Throws<InvalidDataException>(() => editor.ApplyJson(document.ToJsonString())).Message);
        Assert.ThrowsAny<JsonException>(() => editor.ApplyJson(text.Insert(1, "\"day\":21,")));
        Assert.False(editor.History.CanUndo);
        Assert.False(editor.HasChanges);
        first.Remove("invalidField");
        document["day"] = editor.Document.Day == 1 ? 11 : 1;
        editor.ApplyJson(document.ToJsonString());
        Assert.True(editor.History.Undo());
        editor.ApplyJson(text);
        Assert.True(editor.History.CanRedo);
        Assert.Equal(text, editor.ExportJson());
    }

    [Fact]
    public void TerrainReplacementKeepsSlopesAndExistingStylesAndRespectsThemeChoices()
    {
        const string original = "san9pk-tc-1.0.1.0-d20794ae";
        var levels = Enumerable.Range(0, 8).Select(h => new TerrainLevel(h, Enumerable.Repeat(10006, 48).ToArray())).ToArray();
        var forest = new MapTerrainPalette(new(0, 0, true, [0, 1, 2], levels), original);
        var low = new MapCellDefinition(2, 1, 2, 4) { BridgeOrientation = 0 };
        var high = low with { Elevation = 5 };
        Assert.Equal(low with { Terrain = 0, TextureVariant = 1 }, forest.ReplaceTerrain(low));
        Assert.Equal(high with { Terrain = 0, TextureVariant = 1 }, forest.ReplaceTerrain(high));
        var originalForest = high with { Terrain = 0 };
        Assert.Equal(originalForest, forest.ReplaceTerrain(originalForest));

        var style = new TerrainStyle(10, 0, false, [0, 1, 2], levels);
        var water = new MapTerrainPalette(style, original);
        Assert.Equal(1, water.ReplaceTerrain(high).Elevation);
        Assert.False(water.CommonVariant(1));
        Assert.Contains(1, water.VariantsAt(1));

        var custom = new MapTerrainPalette(style with { Levels = [levels[2], levels[6]] }, "custom");
        Assert.Equal(6, custom.ReplaceTerrain(high).Elevation);
        Assert.True(custom.CommonVariant(1));
        Assert.True(custom.CommonHeight(6));
    }

    [Fact]
    public async Task MapGeographyRetainsConstructionInConfiguredUnbuiltRegions()
    {
        using var storage = new AuthoringTestStorage();
        string root = storage.ContentRoot;
        var baseline = Fixture();
        var source = baseline with
        {
            UnbuiltPlaces = [new(3, MapCoordinates.Center(new(3, 1)))],
            RegionNameKeys = new() { [3] = "unbuilt" }, RegionCityIds = new() { [3] = 1 },
            Military = baseline.Military! with
            {
                Facilities = [new(0, 0, 100, new(1, 1), 0, false, true, true, 500000, null, null, null, []),
                    new(6, 1, 100, new(1, 1), 0, true, false, false, 1000, null, null, null, [])],
                Places = baseline.Military.Places.Select(p => p with { FacilityTypeId = 0 }).ToImmutableArray()
            }
        };
        var workspace = await CreateMapEditor(storage.Player, source);
        var manifest = await ScenarioContentFiles.ReadManifestAsync(Path.Combine(root, "scenario"));
        var shared = await ScenarioDataFiles.LoadAsync(root, manifest);
        var geography = MapGeographyCompiler.Compile(workspace.Map, workspace.Geography, await SharedMapSites.ReadScenarioAsync<San9.Content.Scenarios.ScenarioDocument>(root, manifest, default), shared.Definitions);
        var site = Assert.Single(geography.Military!.ConstructionSites.Where(s => s.RegionId == 3));
        Assert.Equal(MapCoordinates.Center(new(3, 1)), site.Position);
        Assert.Equal(6, Assert.Single(site.FacilityIds));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WorldRebuildOnlyRefreshesTheFingerprintForMatchingGeography(bool matches)
    {
        using var storage = new AuthoringTestStorage();
        await CreateMapEditor(storage.Player);
        string root = storage.ContentRoot;
        var manifest = await ScenarioContentFiles.ReadManifestAsync(Path.Combine(root, "scenario"));
        var shared = await ScenarioDataFiles.LoadAsync(root, manifest);
        var document = await SharedMapSites.ReadScenarioAsync<ScenarioDocument>(root, manifest, default);
        var sites = await PackageFiles.ReadAsync<SharedMapSites>(PackageFiles.Resolve(root, manifest.Locations!));
        string mapPath = PackageFiles.Resolve(root, manifest.Map);
        var map = await PackageFiles.ReadAsync<ScenarioMapManifest>(mapPath);
        var layout = map with { Buildings = sites.Buildings(document.Settlements.Select(s => s.Id)) };
        var authored = await PackageFiles.ReadAsync<MapDefinition>(PackageFiles.Resolve(root, map.Definition));
        var effective = layout.ApplyLayout(authored, document, shared.Definitions);
        var compiled = MapGeographyCompiler.Compile(effective, shared.Geography, document, shared.Definitions);
        Assert.NotEmpty(compiled.CityConnections);
        shared = shared with { Geography = matches ? compiled : compiled with { CityConnections = [] } };
        var scenario = document.Compile(shared.Definitions, shared.Officers.Officers, shared.Geography) with
            { ContentSetId = shared.Officers.ContentSetId };
        await File.WriteAllBytesAsync(mapPath, JsonSerializer.SerializeToUtf8Bytes(
            map with { GeographyInputHash = "stale" }, ScenarioContentFiles.DataJsonOptions));
        await ScenarioContentFiles.WriteWorldsAsync(root, shared, [("scenario", scenario, MapEditorText())],
            sharedMap: new(map.Definition, manifest.Geography, manifest.Locations!), sites: sites);
        var updated = await PackageFiles.ReadAsync<ScenarioMapManifest>(mapPath);
        string? expected = matches ? MapGeographyCompiler.InputHash(effective, shared.Geography, document, shared.Definitions) : null;
        Assert.Equal(expected, updated.GeographyInputHash);
        var resolved = MapGeographyCompiler.Resolve(updated, effective, shared.Geography, document, shared.Definitions);
        Assert.Equal(matches, ReferenceEquals(shared.Geography, resolved));
        Assert.Equal(compiled.CityConnections.ToArray(), resolved.CityConnections.ToArray());
    }

    [Fact]
    public async Task MapPublicationReopensThroughTheNormalLoaderAndRejectsStaleDrafts()
    {
        using var storage = new AuthoringTestStorage();
        string root = storage.ContentRoot;
        var workspace = await CreateMapEditor(storage.Player);
        var stale = await MapEditorWorkspace.OpenSharedAsync(storage.Player);
        var resources = MapEditorResources();
        byte[] baseline = await File.ReadAllBytesAsync(Path.Combine(root, "scenario", "map-definition.json"));
        workspace.BeginStroke();
        workspace.Paint(new(3, 1), new(3, 1), 0, c => c with { Elevation = 2, MovementBlocked = true, InfluenceBlocked = true },
            resources.TerrainStyles.ToDictionary(s => s.Id));
        workspace.EndStroke();
        Assert.Throws<InvalidDataException>(() => workspace.MoveBuilding(1, new(7, 1)));
        workspace.MoveBuilding(1, new(2, 1));
        Assert.Equal(MapCoordinates.Center(new(2, 1)), MapCoordinates.Center(workspace.Sites.Sites[1].Cell));
        Assert.Equal(2, workspace.Buildings.Single(b => b.Id == 1).X);
        Assert.Equal(1, workspace.Map.Cells[10].RegionId);
        await workspace.SaveAsync(resources);
        Assert.False(workspace.HasChanges);
        Assert.Equal(baseline, await File.ReadAllBytesAsync(Path.Combine(root, "scenario", "map-definition.json")));
        var loaded = await ScenarioContentFiles.LoadAsync(Path.Combine(root, "scenario"), player: storage.Player);
        Assert.Equal(2, loaded.Scenario.Settlements.Single(s => s.Id == 1).X);
        Assert.Equal(2, loaded.Map.Definition.Cells[11].Elevation);
        Assert.Equal(2, loaded.Scenario.Military!.Elevations[11]);
        Assert.Contains(new MapCell(3, 1), loaded.Scenario.Military.BlockedCells);
        Assert.Contains(new MapCell(3, 1), loaded.Scenario.Military.Geography.BlockedCells);
        Assert.Equal(loaded.Map.Definition.Cells.Select(c => c.Terrain), loaded.Scenario.Military.TerrainIds);
        Assert.Equal(loaded.Map.Definition.Cells.Select(c => c.RegionId), loaded.Scenario.Military.RegionIds);
        _ = new ScenarioSessionDefinition(loaded.Scenario).CreateWorld(42);
        var reopened = await MapEditorWorkspace.OpenSharedAsync(storage.Player);
        Assert.False(reopened.HasChanges);
        Assert.Equal(workspace.Map.Cells, reopened.Map.Cells);
        await reopened.SaveAsync(resources);
        await Assert.ThrowsAsync<InvalidDataException>(() => stale.SaveAsync(resources));
        Assert.Equal(workspace.Map.Cells, (await MapEditorWorkspace.OpenSharedAsync(storage.Player)).Map.Cells);
        var changedCells = (MapCellDefinition[])workspace.Map.Cells.Clone();
        changedCells[11] = changedCells[11] with { MovementBlocked = false };
        string overlay = storage.Player.PlayerPath(Path.Combine(root, "scenario/map-definition.json"));
        await File.WriteAllBytesAsync(overlay, JsonSerializer.SerializeToUtf8Bytes(
            workspace.Map with { Cells = changedCells }, ScenarioContentFiles.DataJsonOptions));
        var refreshed = await ScenarioContentFiles.LoadAsync(Path.Combine(root, "scenario"), player: storage.Player);
        Assert.DoesNotContain(new MapCell(3, 1), refreshed.Scenario.Military!.BlockedCells);
        Assert.False(File.Exists(Path.Combine(root, "scenario", "geography.player.json")));
    }

    [Fact]
    public async Task SharedSitesDriveBothScenarioStatesAndDisplayWithoutWritingScenarioFiles()
    {
        using var storage = new AuthoringTestStorage();
        string root = storage.ContentRoot;
        var source = Fixture();
        source = source with
        {
            Forces = [source.Forces.Single() with { LeaderId = 1 }],
            Officers = [source.Officers.Single() with { State = source.Officers.Single().State with { Status = OfficerStatus.Ruler } }],
            Information = source.Information with { Corps = [source.Information.Corps.Single() with { LeaderId = 1 }] },
            Military = source.Military! with
            {
                Facilities = [new(99, 0, 100, new(1, 1), 0, false, true, true, 500000, null, null, null, []) { IsHarbor = true }],
                Places = source.Military.Places.Select(p => p with { FacilityTypeId = 99 }).ToImmutableArray()
            }
        };
        var first = await CreateMapEditor(storage.Player, source, new([0], [0], 1));
        var firstRoot = Path.Combine(root, "scenario");
        var otherRoot = Path.Combine(root, "other");
        Directory.CreateDirectory(otherRoot);
        var manifest = (await ScenarioContentFiles.ReadManifestAsync(firstRoot)) with { SharedText = "common.json" };
        var text = await PackageFiles.ReadAsync<StaticTextContent>(PackageFiles.Resolve(root, manifest.Text));
        text.Entries.Remove("origin");
        text.Entries.Remove("destination");
        await Write(PackageFiles.Resolve(root, manifest.Text), text);
        await Write(Path.Combine(root, manifest.SharedText), new Dictionary<string, string>());
        await Write(Path.Combine(firstRoot, "content.json"), manifest);
        var peer = manifest with { Scenario = "other/scenario.json", Textures = new("../scenario/textures"),
            Preview = manifest.Preview! with { Id = "other" } };
        var catalog = await PackageFiles.ReadAsync<ContentCatalog>(Path.Combine(root, "catalog.json"));
        async Task Write(string path, object value) => await File.WriteAllBytesAsync(path,
            JsonSerializer.SerializeToUtf8Bytes(value, value.GetType(), ScenarioContentFiles.DataJsonOptions));
        await Write(Path.Combine(otherRoot, "content.json"), peer);
        await Write(Path.Combine(otherRoot, "scenario.json"), SharedMapSites.StateOnly((await SharedMapSites.ReadScenarioAsync<ScenarioDocument>(root, manifest, default)) with { ScenarioId = "other" }));
        await Write(Path.Combine(root, "catalog.json"), catalog with { Scenarios = [.. catalog.Scenarios, new("other", "other")] });

        first = await MapEditorWorkspace.OpenSharedAsync(storage.Player);
        var resources = MapEditorResources();
        var styles = resources.TerrainStyles.ToDictionary(s => s.Id);
        first.RegenerateBlocking();
        first.BeginStroke();
        first.Paint(new(3, 1), new(3, 1), 0, c => c with { Elevation = 2 }, styles);
        first.EndStroke();
        first.SetRegionCity(2, 1);
        await first.SaveAsync(resources);
        Assert.False(File.Exists(Path.Combine(firstRoot, "content.player.json")));
        Assert.False(File.Exists(Path.Combine(firstRoot, "scenario.player.json")));
        string mapPath = storage.Player.PlayerPath(Path.Combine(firstRoot, "map-definition.json"));
        Assert.False(File.Exists(Path.Combine(firstRoot, "map-definition.player.json")));
        byte[] sharedBeforeMove = await File.ReadAllBytesAsync(mapPath);
        var staleNames = await SharedDataEditorWorkspace.OpenAsync(storage.Player);
        staleNames.RenameCity(1, "过期名称");
        first.MoveBuilding(1, new(4, 1));
        await first.SaveAsync(resources);
        await Assert.ThrowsAsync<InvalidDataException>(() => staleNames.SaveAsync());

        var names = await SharedDataEditorWorkspace.OpenAsync(storage.Player);
        names.RenameCity(1, " ");
        await Assert.ThrowsAsync<InvalidDataException>(() => names.SaveAsync());
        names.RenameCity(1, "新[城]");
        Assert.Equal("新[城]", names.RegionNames[1]);
        Assert.True(names.IsCityChanged(1));
        Assert.Contains(names.DirectoryEntries(), entry => entry.Page == "都市" && entry.Name == "新[城]" && entry.Change == DraftChange.Edited);
        names.RestoreCity(1);
        Assert.False(names.HasChanges);
        Assert.True(names.History.Undo());
        await names.SaveAsync();
        Assert.False(names.HasChanges);
        Assert.Equal("新[城]", (await SharedDataEditorWorkspace.OpenAsync(storage.Player)).CityName(1));
        first = await MapEditorWorkspace.OpenSharedAsync(storage.Player);
        Assert.Equal("新[城]", first.SiteName(1));
        Assert.Equal("新[城]", first.RegionName(1));
        Assert.Equal("乙城", first.SiteName(2));
        Assert.False(File.Exists(Path.Combine(firstRoot, "scenario.player.json")));
        Assert.False(File.Exists(Path.Combine(otherRoot, "scenario.player.json")));
        var moved = await ScenarioContentFiles.LoadAsync(firstRoot, player: storage.Player);
        var other = await ScenarioContentFiles.LoadAsync(otherRoot, player: storage.Player);
        Assert.Equal(2, other.Map.Definition.Cells[11].Elevation);
        Assert.Equal(1, other.Scenario.RegionCityIds[2]);
        Assert.Equal(1, moved.Map.Definition.Cells[12].RegionId);
        Assert.Equal(1, other.Map.Definition.Cells[12].RegionId);
        Assert.False(moved.Map.Definition.Cells[12].InfluenceBlocked);
        Assert.False(other.Map.Definition.Cells[12].InfluenceBlocked);
        Assert.Equal(4, other.Map.Buildings.Single(b => b.Id == 1).X);
        Assert.Equal(4, moved.Map.Buildings.Single(b => b.Id == 1).X);
        var selection = await ScenarioContentFiles.LoadSelectionAsync(otherRoot, player: storage.Player);
        Assert.Equal("新[城]", moved.Text.Resolve("origin"));
        Assert.Equal("新[城]", other.Text.Resolve("origin"));
        Assert.Equal("新[城]", selection.Text.Resolve("origin"));
        Assert.Equal(4, selection.Scenario.Settlements.Single(s => s.Id == 1).X);
        var scenarioEditor = await ScenarioEditorWorkspace.OpenAsync(storage.Player, "other");
        Assert.Equal("新[城]", scenarioEditor.Name(scenarioEditor.Settlement(1)));
        var document = scenarioEditor.Document;
        scenarioEditor.Update(document with { Settlements = document.Settlements.Select(s =>
            s.Id == 1 ? s with { Soldiers = 123 } : s).ToArray() });
        await scenarioEditor.SaveAsync();
        var player = await PackageFiles.ReadAsync<JsonElement>(scenarioEditor.PlayerScenarioPath);
        Assert.False(player.GetProperty("settlements")[0].TryGetProperty("x", out _));
        Assert.False(player.GetProperty("militaryPlaces")[0].TryGetProperty("position", out _));
        var edited = (await ScenarioContentFiles.LoadAsync(otherRoot, player: storage.Player)).Scenario.Settlements.Single(s => s.Id == 1);
        Assert.Equal(123u, edited.Soldiers);
        Assert.Equal(new MapCell(4, 1), edited.Cell);
        Assert.Equal(other.Map.Definition.Cells, (await MapEditorWorkspace.OpenSharedAsync(storage.Player)).Map.Cells);

        // A shared manual exception still wins inside this scenario's moved harbor radius.
        first.BeginStroke();
        first.Paint(new(3, 1), new(3, 1), 0, c => c with { InfluenceBlocked = true }, styles, paintBlocking: true);
        first.EndStroke();
        await first.SaveAsync(resources);
        Assert.True((await ScenarioContentFiles.LoadAsync(firstRoot, player: storage.Player)).Map.Definition.Cells[11].InfluenceBlocked);
        sharedBeforeMove = await File.ReadAllBytesAsync(mapPath);

        first.BeginStroke();
        first.Paint(new(4, 1), new(4, 1), 0, c => c with { RegionId = 2 }, styles);
        first.EndStroke();
        var failure = await Assert.ThrowsAsync<InvalidDataException>(() => first.SaveAsync(resources));
        Assert.Contains("锚点", failure.Message);
        Assert.Equal(sharedBeforeMove, await File.ReadAllBytesAsync(mapPath));
        Assert.True(first.HasChanges);
    }

    [Fact]
    public async Task OpeningSharedMapDoesNotReadScenarioEntriesOrWorldState()
    {
        using var storage = new AuthoringTestStorage();
        string root = storage.ContentRoot;
        await CreateMapEditor(storage.Player);
        File.Delete(Path.Combine(root, "scenario", "content.json"));
        File.Delete(Path.Combine(root, "scenario", "scenario.json"));
        var workspace = await MapEditorWorkspace.OpenSharedAsync(storage.Player);
        workspace.MoveBuilding(1, new(3, 1));
        Assert.Equal(new MapCell(3, 1), workspace.Sites.Sites[1].Cell);
        workspace.Undo();
        Assert.False(workspace.HasChanges);
    }

    [Fact]
    public async Task MapFillPreviewsOnlyReachableCellsAndCommitsBlockingAsOneStroke()
    {
        using var storage = new AuthoringTestStorage();
        var workspace = await CreateMapEditor(storage.Player, blockingDefaults: new([1], [], 2));
        var styles = MapEditorResources().TerrainStyles.Append(new TerrainStyle(1, 1, true, [0],
            [new(1, Enumerable.Repeat(10006, 16).ToArray())])).ToDictionary(s => s.Id);
        var before = workspace.Snapshot();
        long revision = workspace.Revision;
        var terrain = workspace.PreviewFill(new(0, 0), MapFillField.Terrain, c => c with { Terrain = 1 }, styles);
        Assert.Equal(24, terrain.Indices.Count);
        Assert.Equal(revision, workspace.Revision);
        Assert.False(workspace.CanUndo);
        Assert.False(workspace.HasChanges);
        Assert.Throws<InvalidDataException>(() => workspace.PreviewFill(new(-1, 0), MapFillField.Region, c => c, styles));
        Assert.Throws<InvalidDataException>(() => workspace.PreviewFill(new(0, 0), MapFillField.Terrain,
            c => c with { Elevation = c.RegionId == 1 ? 2 : 9 }, styles));
        Assert.Equal(before.Cells, workspace.Map.Cells);
        terrain.Apply();
        Assert.All(workspace.Map.Cells, c => { Assert.Equal(1, c.Terrain); Assert.True(c.InfluenceBlocked); });
        Assert.Throws<InvalidDataException>(terrain.Apply);
        workspace.Undo();
        Assert.Equal(before.Cells, workspace.Map.Cells);
        Assert.False(workspace.CanUndo);
        var unchanged = workspace.PreviewFill(new(7, 2), MapFillField.Region, c => c, styles);
        Assert.Empty(unchanged.Indices);
        unchanged.Apply();
        Assert.True(workspace.CanRedo);
        var region = workspace.PreviewFill(new(0, 0), MapFillField.Region, c => c with { RegionId = 2 }, styles);
        workspace.BeginStroke();
        workspace.Paint(new(1, 0), new(1, 0), 0, c => c with { RegionId = 2 }, styles);
        workspace.Paint(new(0, 1), new(0, 1), 0, c => c with { RegionId = 2 }, styles);
        workspace.EndStroke();
        Assert.Throws<InvalidDataException>(region.Apply);
        var isolated = workspace.PreviewFill(new(0, 0), MapFillField.Region, c => c with { RegionId = 2 }, styles);
        Assert.Equal(0, Assert.Single(isolated.Indices));
        isolated.Apply();
        Assert.Equal(1, workspace.Map.Cells[9].RegionId);
        Assert.Equal(2, workspace.Map.Cells[0].RegionId);
        workspace.Undo();
        Assert.Equal(1, workspace.Map.Cells[0].RegionId);
    }

    [Fact]
    public async Task MapStrokesValidateInputsAndUndoTerrainWithItsBlockingChanges()
    {
        using var storage = new AuthoringTestStorage();
        string root = storage.ContentRoot;
        var workspace = await CreateMapEditor(storage.Player, blockingDefaults: new([1], [], 2));
        var styles = MapEditorResources().TerrainStyles.Append(new TerrainStyle(1, 1, true, [0],
            [new(1, Enumerable.Repeat(10006, 16).ToArray())])).ToDictionary(s => s.Id);
        var before = workspace.Snapshot();
        workspace.BeginStroke();
        Assert.Equal(2, workspace.Paint(new(1, 1), new(2, 1), 0, cell => cell with { Terrain = 1 }, styles));
        workspace.EndStroke();
        Assert.True(workspace.Map.Cells[10].InfluenceBlocked);
        Assert.True(workspace.Map.Cells[1].MovementBlocked);
        Assert.False(workspace.Map.Cells[7].MovementBlocked);
        Assert.True(workspace.Map.Cells[11].MovementBlocked);
        workspace.Undo();
        Assert.False(workspace.HasChanges);
        Assert.Equal(before.Cells, workspace.Map.Cells);
        workspace.Redo();
        Assert.True(workspace.Map.Cells[1].MovementBlocked);
        workspace.Undo();
        workspace.BeginStroke();
        Assert.Throws<InvalidDataException>(() => workspace.Paint(new(0, 0), new(7, 0), 0,
            cell => cell with { Elevation = cell.RegionId == 1 ? 2 : 9 }, styles));
        workspace.CancelStroke();
        Assert.False(workspace.HasChanges);
        Assert.True(workspace.RegenerateBlocking() > 0);
        Assert.True(workspace.Map.Cells[7].MovementBlocked);
        Assert.False(workspace.Map.Cells[9].MovementBlocked);
        Assert.Equal(0, workspace.RegenerateBlocking());
        workspace.Undo();
        Assert.Equal(before.Cells, workspace.Map.Cells);
        Assert.False(workspace.HasChanges);
    }

    [Fact]
    public async Task MovingAHarborUpdatesOldAndNewShoreBlockingAndPreservesRemoteOverrides()
    {
        using var storage = new AuthoringTestStorage();
        string root = storage.ContentRoot;
        var source = Fixture();
        source = source with
        {
            Military = source.Military! with
            {
                Facilities = [new(99, 0, 100, new(1, 1), 0, false, true, true, 500000, null, null, null, [])
                    { IsHarbor = true }],
                Places = source.Military.Places.Select(p => p with { FacilityTypeId = 99 }).ToImmutableArray()
            }
        };
        var workspace = await CreateMapEditor(storage.Player, source, new([0], [0], 1));
        workspace.BeginStroke();
        workspace.Paint(new(5, 1), new(5, 1), 0, cell => cell with { MovementBlocked = false },
            MapEditorResources().TerrainStyles.ToDictionary(s => s.Id));
        workspace.EndStroke();
        var before = workspace.Snapshot();
        Assert.False(before.Cells[8].InfluenceBlocked);
        Assert.True(before.Cells[11].InfluenceBlocked);
        workspace.MoveBuilding(1, new(2, 1));
        Assert.True(workspace.Map.Cells[8].InfluenceBlocked);
        Assert.False(workspace.Map.Cells[11].InfluenceBlocked);
        Assert.False(workspace.Map.Cells[10].MovementBlocked);
        Assert.Equal(before.Cells[13], workspace.Map.Cells[13]);
        var moved = workspace.Snapshot();
        workspace.Undo();
        Assert.Equal(before.Cells, workspace.Map.Cells);
        Assert.Equal(new MapCell(0, 1), workspace.Sites.Sites[1].Cell);
        workspace.Redo();
        Assert.Equal(moved.Cells, workspace.Map.Cells);
        Assert.Equal(new MapCell(2, 1), workspace.Sites.Sites[1].Cell);
        workspace.MoveBuilding(1, new(5, 1));
        Assert.False(workspace.Map.Cells[14].InfluenceBlocked); // Within both harbor radii.
        workspace.MoveBuilding(1, new(0, 1));
        Assert.False(workspace.Map.Cells[14].InfluenceBlocked); // The second harbor still covers this tile.

        var rules = await SharedDataEditorWorkspace.OpenAsync(storage.Player);
        rules.SetFacilityHarbor(99, false);
        await rules.SaveAsync();
        var disabled = await ScenarioContentFiles.LoadAsync(Path.Combine(root, "scenario"), player: storage.Player);
        Assert.True(disabled.Map.Definition.Cells[14].InfluenceBlocked);
        Assert.Contains(new MapCell(6, 1), disabled.Scenario.Military!.Geography.BlockedCells);
        rules.SetFacilityHarbor(99, true);
        await rules.SaveAsync();
        Assert.False((await ScenarioContentFiles.LoadAsync(Path.Combine(root, "scenario"), player: storage.Player)).Map.Definition.Cells[14].InfluenceBlocked);
    }

    [Fact]
    public async Task MapLabelVisibilityCanBeSavedWithoutReadingScenarioState()
    {
        using var storage = new AuthoringTestStorage();
        string root = storage.ContentRoot;
        var editor = await CreateMapEditor(storage.Player);
        var resources = MapEditorResources();
        var styles = resources.TerrainStyles.ToDictionary(t => t.Id);
        var manifest = await ScenarioContentFiles.ReadManifestAsync(Path.Combine(root, "scenario"));
        await File.WriteAllTextAsync(PackageFiles.Resolve(root, manifest.Scenario), "unavailable");
        editor.BeginStroke();
        editor.Paint(new(3, 1), new(3, 1), 0, c => c with { HideRegionName = true }, styles);
        editor.EndStroke();
        await editor.SaveAsync(resources);
        Assert.True((await MapEditorWorkspace.OpenSharedAsync(storage.Player)).Map.Cells[11].HideRegionName);
    }

    private static MapResources MapEditorResources()
    {
        ImageAsset Asset(string id) => new(id, "fixture/" + id + ".png", 1, 1);
        var assets = new List<ImageAsset> { Asset("cloud-fill") };
        assets.AddRange(Enumerable.Range(10794, 12).Select(id => Asset($"boundary-{id}")));
        foreach (int resource in Enumerable.Range(5663, 312))
            foreach (string transparency in new[] { "alpha", "key" }) assets.Add(Asset($"building-{resource}-{transparency}"));
        var masks = Enumerable.Range(10806, 162).Select(id => new MapMask(id, $"weight-{id}", $"coverage-{id}")).ToArray();
        assets.AddRange(masks.SelectMany(m => new[] { Asset(m.WeightAsset), Asset(m.CoverageAsset) }));
        var seasons = new[] { "spring", "summer", "autumn", "winter" }.Select(id =>
            new MapSeason(id, Enumerable.Range(10006, 771).Select(resource =>
                new ImageAsset(resource.ToString(), $"fixture/{id}/{resource}.png", 1, 1)).ToArray())).ToArray();
        var clips = Enumerable.Range(0, 51).Select(c => $"flag-cloth-{c}")
            .Concat(Enumerable.Range(0, 2).SelectMany(v => Enumerable.Range(0, 186).Select(g => $"flag-glyph-{v}-{g}")))
            .Concat(Enumerable.Range(0, 8).Select(d => $"soldier-{d}"))
            .Concat(["flag-pole-back", "flag-pole-front"])
            .Select(id => new MapAnimationClip(id, ["cloud-fill"], 100, [])).ToArray();
        return new(seasons, assets.ToArray(), masks,
            [new(9, [new(false, false, 5663, 0, 0)])], clips, new int[288], new int[16], [], new byte[32])
        {
            TerrainStyles = [new(0, 1, true, [0], [new(1, Enumerable.Repeat(10006, 16).ToArray()), new(2, Enumerable.Repeat(10007, 16).ToArray())])]
        };
    }
    private static TextCatalog MapEditorText() => new(TextCatalog.CurrentSchemaVersion, new()
    {
        ["force"] = "势力", ["origin"] = "甲城", ["destination"] = "乙城", ["officer"] = "武将", ["unbuilt"] = "空白地域"
    });

    private static async Task<MapEditorWorkspace> CreateMapEditor(PlayerContentPaths player, ScenarioInitialState? source = null,
        MapBlockingDefaults? blockingDefaults = null)
    {
        string root = player.ContentRoot;
        var baseline = source ?? Fixture();
        var scenario = baseline with
        {
            Settlements = baseline.Settlements.Select(s => s with { Kind = SettlementKind.City }).ToArray(),
            RegionNameKeys = new(baseline.RegionNameKeys) { [1] = "origin", [2] = "destination" },
            RegionCityIds = new(baseline.RegionCityIds) { [1] = 1, [2] = 2 }
        };
        var text = MapEditorText();
        var map = new MapDefinition(MapDefinition.CurrentSchemaVersion, "fixture", 8, 3,
            Enumerable.Range(0, 24).Select(i => new MapCellDefinition(0, 1, 0,
                baseline.UnbuiltPlaces.FirstOrDefault(p => MapCoordinates.Cell(p.Position) == new MapCell(i % 8, i / 8))?.Id ??
                (i % 8 < 4 ? 1 : 2)) { Construction = ConstructionSurface.General }).ToArray(), [new(0, 100)])
        { BlockingDefaults = blockingDefaults ?? new([], [], 2) };
        var content = new ScenarioContent(ScenarioContent.CurrentSchemaVersion, new("textures"),
            new(map, [new(1, 0, 1, 0), new(2, 7, 1, 0)]), scenario, text, [])
        { Preview = new(scenario.ScenarioId, "custom", 190, 1, "地图测试", "地图测试", []) };
        const string locations = "scenario/places.json";
        var sites = content.Map.Buildings.ToDictionary(b => b.Id, b =>
        {
            var place = scenario.Military!.Places.Single(p => p.Id == b.Id);
            return new MapSite(scenario.RegionNameKeys[b.Id], new(b.X, b.Y), place.Footprint, place.FacilityTypeId, true) { DisplayType = b.FixedType };
        });
        foreach (var place in scenario.UnbuiltPlaces)
            sites.Add(place.Id, new(scenario.RegionNameKeys[place.Id], MapCoordinates.Cell(place.Position), new(1, 1), null, false));
        await ScenarioContentFiles.WriteAsync(Path.Combine(root, "scenario"), content, resourceRoot: root, locations: locations);
        await File.WriteAllBytesAsync(Path.Combine(root, locations), JsonSerializer.SerializeToUtf8Bytes(new SharedMapSites(sites, scenario.RegionNameKeys.Values.Distinct().ToDictionary(key => key, key => text.Entries[key])), PackageFiles.JsonOptions));
        var catalog = new ContentCatalog(ContentCatalog.CurrentSchemaVersion, "scenario/textures", "opening.json", [new(scenario.ScenarioId, "scenario")])
        { OfficerFlags = "flags.json", Definitions = "scenario/definitions.json", OfficerDefaults = "scenario/officer-defaults.json",
            SharedMap = new("scenario/map-definition.json", "scenario/geography.json", locations) };
        await File.WriteAllTextAsync(Path.Combine(root, "catalog.json"), JsonSerializer.Serialize(catalog, PackageFiles.JsonOptions), System.Text.Encoding.UTF8);
        return await MapEditorWorkspace.OpenSharedAsync(player);
    }
}
