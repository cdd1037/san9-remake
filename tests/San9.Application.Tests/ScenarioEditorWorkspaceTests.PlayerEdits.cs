using System.Text.Json;
using System.Text.Json.Nodes;
using San9.Application.Authoring;
using San9.Content.Mods;
using San9.Content.Packages;
using San9.Content.Scenarios;

namespace San9.Application.Tests;

public sealed partial class ScenarioTechnologyEditorTests : ScenarioEditorFixture
{
    [Fact]
    public async Task WorkspaceDoesNotRevertNewBaseAbilitiesNamesOrUnrelatedSetMembers()
    {
        await CreateTechnologyScenario();
        var editor = await SharedDataEditorWorkspace.OpenAsync(Player);
        editor.SetOfficer(editor.GetOfficer(1) with { War = 88, LearnedTactics = [7002] });
        editor.SetTactic(editor.GetTactic(7002) with { CompatibleFormations = [200] });
        await editor.SaveAsync();
        var original = await PackageFiles.ReadAsync<OfficerDefaultsCatalog>(editor.OfficerPath);
        var changed = original with
        {
            Officers = original.Officers.Select(p => p.Id != 1 ? p : p with
                { Name = "新姓名", Politics = 90, LearnedTactics = [7005] }).ToArray(),
            NextOfficerId = 1200
        };
        var effective = await PlayerOfficerFiles.LoadAsync(changed, Player.Officers, default);
        var person = effective.Officers.Single(o => o.Id == 1);
        Assert.Equal(88, person.War);
        Assert.Equal("新姓名", person.Name);
        Assert.Equal(90, person.Politics);
        Assert.Equal([7002, 7005], person.LearnedTactics);
        Assert.Equal(1200, effective.NextOfficerId);
        var rules = await PackageFiles.ReadAsync<ScenarioDefinitions>(editor.DefinitionPath);
        var patch = await PackageFiles.ReadAsync<PlayerDataEdit>(editor.PlayerDefinitionPath);
        Assert.Equal("sharedRules", patch.Target);
        Assert.DoesNotContain("foodExchangeRate", patch.Operations.GetRawText());
        var next = rules with { Military = rules.Military! with
        {
            Tactics = [.. rules.Military.Tactics.Select(t => t.Id == 7002 ? t with { CompatibleFormations = [201, 100] } : t)]
        } };
        var merged = PlayerRuleFiles.Apply(next, patch);
        Assert.Equal(new[] { 100, 200 }, merged.Military!.Tactics.Single(t => t.Id == 7002).CompatibleFormations);
        Assert.Throws<InvalidDataException>(() => PlayerRuleFiles.Apply(next, patch with { SchemaVersion = 99 }));
        Assert.Throws<InvalidDataException>(() => PlayerRuleFiles.Apply(next, patch with { Target = "sharedOfficers" }));
    }

    [Fact]
    public async Task IndependentShipModsPreserveBothTechnologyTrainingAndPriorityReferences()
    {
        await CreateTechnologyScenario();
        var library = new ModLibrary(_storage.UserRoot);
        string[] ids = ["fleet.one", "fleet.two"];
        var published = new Dictionary<int, int>();
        foreach (string mod in ids)
        {
            var plan = library.Plan(mod, new([]));
            var editor = await SharedDataEditorWorkspace.OpenAsync(new(_root, library.Workspace(plan.Profile)));
            var ship = await editor.CopyFormationWithTechnologyAsync(201);
            int tech = ship.RequiredTacticId!.Value;
            editor.SetNavalPriority(ship.Id, 1);
            editor.SetNavalTraining(ship.Id, tech, true);
            editor.SetNavalTraining(201, tech, true);
            editor.SetOfficer(editor.GetOfficer(1) with { LearnedTactics = [tech] });
            await editor.SaveAsync();
            await library.PublishAsync(_root, plan, new(mod, mod, "1.0.0"));
            published.Add(ModPatches.StableId($"{mod}:formation.{ship.Id}"), ModPatches.StableId($"{mod}:tactic.{tech}"));
        }
        using var overlay = await library.ComposeAsync(_root, library.Plan("together", new([.. ids])));
        var game = await ScenarioContentFiles.LoadScenarioAsync(Path.Combine(overlay.ContentRoot, "scenario"));
        var training = game.Military!.CompanionCombat!.NavalTraining.ToDictionary(t => t.FormationId);
        foreach (var (ship, tactic) in published)
        {
            Assert.Equal(tactic, game.Military.Formations.Single(f => f.Id == ship).RequiredTacticId);
            Assert.Contains(ship, game.AiPolicy.Military.NavalPriority);
            Assert.Equal(tactic, Assert.Single(training[ship].LearnedTacticIds));
            Assert.Contains(tactic, training[201].LearnedTacticIds);
            Assert.Contains(tactic, game.OfficerCatalog[1].LearnedTactics);
        }
        Assert.Empty(overlay.Conflicts);
    }

    [Fact]
    public async Task Upgrade052WorkspaceSnapshotsOfficersAndMilitaryPlacesWithoutTouchingTheSource()
    {
        await CreateTechnologyScenario();
        var editor = await SharedDataEditorWorkspace.OpenAsync(Player);
        var rules = JsonNode.Parse(await File.ReadAllBytesAsync(editor.DefinitionPath))!;
        rules["schemaVersion"] = 13;
        foreach (var row in rules["military"]!["tactics"]!.AsArray()) row!["effectRadius"] = 3;
        var edited = rules.DeepClone();
        edited["military"]!["formations"]![2]!["requiredTacticId"] = null;
        edited["information"]!["formations"]![2]!["name"] = "旧版船型";
        var snapshot = await AuthoringTestStorage.WriteJsonAsync(editor.PlayerDefinitionPath, new { baseline = rules, edited });
        var original = await PackageFiles.ReadAsync<OfficerDefaultsCatalog>(editor.OfficerPath);
        var people = await AuthoringTestStorage.WriteJsonAsync(Player.Officers, original with
            { Officers = [editor.GetOfficer(1) with { War = 95 }] });
        var manifestPath = Path.Combine(Package, "content.json");
        var manifest = JsonNode.Parse(await File.ReadAllBytesAsync(manifestPath))!;
        manifest["schemaVersion"] = 265;
        manifest["preview"]!["title"] = "旧玩家剧本";
        var preview = await AuthoringTestStorage.WriteJsonAsync(Player.PlayerPath(manifestPath), manifest);
        var worldPath = Path.Combine(Package, "scenario.json");
        var world = JsonNode.Parse(await File.ReadAllBytesAsync(worldPath))!;
        world["schemaVersion"] = 10;
        world["day"] = 11;
        foreach (var place in world["militaryPlaces"]!.AsArray())
            foreach (string field in new[] { "footprint", "canDemolish", "woundedRecovery", "combat", "attack", "destroyedAtZeroDurability" })
                place![field] = place[field]!["value"]?.DeepClone();
        var savedWorld = await AuthoringTestStorage.WriteJsonAsync(Player.PlayerPath(worldPath), world);
        string marker = Path.Combine(_storage.UserRoot, "content-edits", "migration.json");
        await AuthoringTestStorage.WriteJsonAsync(marker, new { schemaVersion = 1 });
        var library = new ModLibrary(_storage.UserRoot);
        await library.UpgradeAsync(_root, _storage.UserRoot, "legacy052");
        using var overlay = await library.ComposeAsync(_root, library.Plan("play", new(["legacy052"])));
        string package = Path.Combine(overlay.ContentRoot, "scenario");
        var scenario = await ScenarioContentFiles.LoadScenarioAsync(package);
        Assert.Equal(11, scenario.Day);
        Assert.Equal("旧玩家剧本", (await ScenarioContentFiles.ReadManifestAsync(package)).Preview!.Title);
        Assert.Equal("旧版船型", scenario.Information.Formations.Single(f => f.Id == 201).Name);
        Assert.Null(scenario.Military!.Formations.Single(f => f.Id == 201).RequiredTacticId);
        Assert.Equal(95, scenario.OfficerCatalog[1].War);
        Assert.Equal(snapshot, await File.ReadAllBytesAsync(editor.PlayerDefinitionPath));
        Assert.Equal(people, await File.ReadAllBytesAsync(Player.Officers));
        Assert.Equal(preview, await File.ReadAllBytesAsync(Player.PlayerPath(manifestPath)));
        Assert.Equal(savedWorld, await File.ReadAllBytesAsync(Player.PlayerPath(worldPath)));
        Assert.Equal(1, JsonSerializer.Deserialize<JsonElement>(await File.ReadAllBytesAsync(marker)).GetProperty("schemaVersion").GetInt32());
    }
}
