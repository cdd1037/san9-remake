using System.Text.Json;
using System.Text.Json.Nodes;
using San9.Application.Authoring;
using San9.Application.Presentation;
using San9.Content.Interface;
using San9.Content.Packages;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;

namespace San9.Application.Tests;

public abstract class ScenarioEditorFixture : IDisposable
{
    private protected readonly AuthoringTestStorage _storage = new();
    protected string _root => _storage.ContentRoot;
    protected PlayerContentPaths Player => _storage.Player;
    protected string Package => Path.Combine(_root, "scenario");
    protected const string ScenarioId = "g01-public";

    protected async Task Create(ScenarioInitialState? scenario = null)
    {
        scenario ??= G01ScenarioTests.Fixture();
        scenario = scenario with { Settlements = scenario.Settlements.Select(s => s with { Kind = SettlementKind.City }).ToArray() };
        var entries = scenario.Forces.Select(f => f.NameKey).Concat(scenario.Settlements.Select(s => s.NameKey))
            .Concat(scenario.Officers.Select(o => o.NameKey))
            .Concat(scenario.RegionNameKeys.Values).Distinct(StringComparer.Ordinal).ToDictionary(key => key, key => key);
        entries[TextCatalog.ScenarioTitleKey] = "原剧本";
        var text = new TextCatalog(TextCatalog.CurrentSchemaVersion, entries);
        var shared = SharedScenarioData.From(scenario, "shared/definitions.json", "shared/officers.json", "shared/geography.json", text);
        await ScenarioDataFiles.WriteSharedAsync(_root, shared);
        var content = new ScenarioContent(ScenarioContent.CurrentSchemaVersion, new("../textures"),
            AuthoringTestStorage.EmptyMap(scenario), scenario, text, [])
        { Preview = new(ScenarioId, "historical", 190, 1, "原剧本", "原简介", new() { [1] = "color-1", [2] = "color-2" }) };
        await ScenarioContentFiles.WriteAsync(Package, content, resourceRoot: _root, sharedScenario: shared);
        await _storage.WriteCatalogAsync(shared, [new(ScenarioId, "scenario")]);
    }

    protected static ScenarioInitialState TacticScenario()
    {
        var scenario = G01ScenarioTests.Fixture();
        return scenario with
        {
            Forces = [scenario.Forces[0], scenario.Forces[1] with { ProvidedTactics = [7001, 7003, 7004] }],
            Military = new(4, 4, [.. Enumerable.Repeat(0, 16)], [new(0, 1, null)], [],
                [.. scenario.Settlements.Select(s => new BattlefieldPlace(s.Id, s.Position, new(1, 1)))])
            {
                Tactics = [new(7001, null, TacticEffect.FacilityAttack, 0, 0, 0, false, false, []) { FacilityAttack = new(true, 0) },
                    new(7002, 4, TacticEffect.FormationTechnology, 0, 0, 0, false, false, []),
                    new(7003, 4, TacticEffect.Martial, 1, 3, 0, false, false, []),
                    new(7004, 7, TacticEffect.Trap, 1, 3, 0, false, false, []),
                    new(7005, 6, TacticEffect.Construction, 0, 0, 0, false, false, []),
                    new(7000, 3, TacticEffect.Martial, 1, 3, 0, true, true, [])]
            },
            Information = scenario.Information with { Tactics = [new(7000, "连弩"), new(7001, "落石"), new(7002, "楼船"),
                new(7003, "箭雨"), new(7004, "火陷"), new(7005, "营造")] }
        };
    }

    protected static ScenarioInitialState TreasureScenario()
    {
        var scenario = G01ScenarioTests.Fixture();
        return scenario with
        {
            RegionNameKeys = new() { [1] = "region.city", [701] = "region.remote" },
            RegionCityIds = new() { [1] = 1, [701] = 2 },
            UnbuiltPlaces = [new(701, MapCoordinates.Center(new(3, 3)))],
            Officers = scenario.Officers.Select(o => o.State.Id == 6 ? o with { State = o.State with { IsDormant = true, Status = OfficerStatus.Dead } } : o).ToArray(),
            Information = scenario.Information with
            {
                Treasures = [new(7001, "treasure.weapon", 1, 10, null) { AbilityBonuses = new(5, 0, 0, 0) },
                    new(7002, "treasure.book", 8, 0, null), new(7003, "treasure.disabled", 11, 0, null)],
                TreasureStates = [new(7001, new OfficerTreasurePlacement(1)), new(7002, new RegionTreasurePlacement(701))]
            }
        };
    }

    public void Dispose() => _storage.Dispose();
}

public sealed partial class ScenarioEditorWorkspaceTests : ScenarioEditorFixture
{
    [Fact]
    public async Task OpeningRosterAndDraftSharePlayerProfilesAndRespectScenarioOverrides()
    {
        var fixture = G01ScenarioTests.Fixture();
        await Create(fixture with { NaturalDeathsEnabled = true, Settlements = [.. fixture.Settlements,
            new(30, "city.empty", null, 3, 1, 0, 100, 100, 0, [])] });
        var person = OfficerDefaults.Create(9001) with { BirthYear = 170 };
        var defaults = await PackageFiles.ReadAsync<OfficerDefaultsCatalog>(Path.Combine(_root, "shared/officers.json"));
        Task Save(OfficerDefaults profile) => AuthoringTestStorage.WriteJsonAsync(Player.Officers,
            PlayerOfficerFiles.Describe(defaults, defaults with { Officers = [.. defaults.Officers, profile] }));
        await Save(person);
        var reader = new OpeningScenarioReader(Player, default);
        var roster = await reader.LoadRosterAsync(ScenarioId, default);
        Assert.Equal(person.Id, Assert.Single(roster.Candidates).Id);
        Assert.Equal(new OpeningAvailability(OpeningRestriction.None, OpeningRestriction.None, 1, 0, 0, 1),
            OpeningAvailability.From(roster));

        await Save(person with { BirthYear = 189 });
        var data = await reader.LoadDraftAsync(ScenarioId, default);
        var draft = new NewGameDraft(data.Scenario, data.Text, data.IllustrationRoles);
        Assert.Equal(OpeningAvailability.From(roster), OpeningAvailability.From(draft));
        Assert.Equal(person.BirthYear, Assert.Single(draft.Candidates).BirthYear);
        var selection = await ScenarioContentFiles.LoadSelectionAsync(Package, player: Player);
        Assert.Equal(selection.Text.Resolve(TextCatalog.ScenarioTitleKey), draft.Text.Resolve(TextCatalog.ScenarioTitleKey));
        Assert.Equal(selection.IllustrationRoles, data.IllustrationRoles);

        var next = new OpeningScenarioReader(Player, default);
        Assert.Equal(new OpeningAvailability(OpeningRestriction.Age, OpeningRestriction.None, 0, 0, 0, 1),
            OpeningAvailability.From(await next.LoadRosterAsync(ScenarioId, default)));
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        editor.Update(editor.Document with { NaturalDeathsEnabled = false });
        var copy = await editor.SaveAsAsync("无视寿命", "简介", editor.Preview.CategoryId);
        var alternate = await next.LoadRosterAsync(copy.Id, default);
        Assert.False(alternate.NaturalDeathsEnabled);
        Assert.Equal(1, OpeningAvailability.From(alternate).ManualCount);
        var other = await next.LoadDraftAsync(copy.Id, default);
        Assert.Equal("无视寿命", other.Text.Resolve(TextCatalog.ScenarioTitleKey));
        Assert.Equal(OpeningAvailability.From(alternate),
            OpeningAvailability.From(new NewGameDraft(other.Scenario, other.Text, other.IllustrationRoles)));
    }

    [Fact]
    public async Task OpeningRosterDoesNotReadRulesGeographyOrPresentation()
    {
        await Create();
        var manifest = await ScenarioContentFiles.ReadManifestAsync(Package);
        foreach (string path in new[] { manifest.Definitions, manifest.Geography, manifest.Map, manifest.Text, manifest.Illustrations })
            File.Delete(PackageFiles.Resolve(_root, path));
        var reader = new OpeningScenarioReader(Player, default);
        var roster = await reader.LoadRosterAsync(ScenarioId, default);
        Assert.Empty(roster.Candidates);
        Assert.Equal(OpeningRestriction.NoCandidates, OpeningAvailability.From(roster).Create);
        await Assert.ThrowsAsync<FileNotFoundException>(() => reader.LoadDraftAsync(ScenarioId, default));
    }

    [Fact]
    public async Task SaveAsPublishesDraftAlongsideSourceAndLaterSavesOnlyEditTheCopy()
    {
        var fixture = G01ScenarioTests.Fixture();
        await Create(fixture with { Settlements = [.. fixture.Settlements, new(30, "city.empty", null, 3, 1, 0, 100, 100, 0, [])] });
        var source = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        source.Update(source.Document with { Year = 211, Settlements = source.Document.Settlements.Select(s =>
            s.Id == 30 ? s with { OwnerId = 2, CorpsId = source.Document.Information.Corps.Single(c => c.OwnerId == 2 && c.IsRoot).Id } : s).ToArray() });
        var preview = await source.SaveAsAsync("独立剧本", "开局简介");
        Assert.Equal("expansion", preview.CategoryId);
        var catalog = await ContentCatalogFiles.LoadAsync(_root, player: Player);
        Assert.Equal(2, catalog.Scenarios.Length);
        Assert.False(File.Exists(Path.Combine(_root, "player-scenarios.json")));
        Assert.False(Directory.Exists(Path.Combine(_root, "player-scenarios")));
        var previews = await ContentCatalogFiles.LoadPreviewsAsync(_root, catalog, player: Player);
        Assert.Equal(["historical", "expansion"], previews.Select(p => p.CategoryId));
        Assert.Equal("原剧本", previews.Single(p => p.Id == ScenarioId).Title);
        Assert.Equal("color-2", previews.Single(p => p.Id == preview.Id).CityColors[30]);
        var package = PackageFiles.Resolve(_root, catalog.RequireScenario(preview.Id).Package);
        var selection = await ScenarioContentFiles.LoadSelectionAsync(package, player: Player);
        Assert.Equal(211, selection.Scenario.Year);
        Assert.Equal("独立剧本", selection.Text.Resolve(TextCatalog.ScenarioTitleKey));
        var copy = await ScenarioEditorWorkspace.OpenAsync(Player, preview.Id);
        Assert.False(copy.HasChanges);
        copy.Update(copy.Document with { Year = 212 });
        await copy.SaveAsync();
        var originalWorld = (await ScenarioContentFiles.LoadAsync(Package, player: Player)).Scenario;
        var copyWorld = (await ScenarioContentFiles.LoadAsync(package, player: Player)).Scenario;
        Assert.Equal(190, GameSession.Start(originalWorld, 1).Snapshot.Clock.Year);
        Assert.Equal(212, GameSession.Start(copyWorld, 1).Snapshot.Clock.Year);
        Assert.Null(originalWorld.Settlements.Single(s => s.Id == 30).OwnerId);
        Assert.Equal(2, copyWorld.Settlements.Single(s => s.Id == 30).OwnerId);
        Assert.False(File.Exists(source.PlayerScenarioPath));
        Assert.Equal(2, (await SharedDataEditorWorkspace.OpenAsync(Player)).ScenarioCount);
    }

    [Fact]
    public async Task SaveAsRejectsInvalidDraftBeforePublishingAnEntry()
    {
        await Create();
        var workspace = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        workspace.Update(workspace.Document with { Day = 4 });
        await Assert.ThrowsAsync<InvalidDataException>(() => workspace.SaveAsAsync("副本", "简介", workspace.Preview.CategoryId));
        Assert.Single((await ContentCatalogFiles.LoadAsync(_root, player: Player)).Scenarios);
        Assert.True(workspace.HasChanges);
    }

    [Fact]
    public async Task AuthoredForceGarrisonAndDiplomacyReachTheIndependentWorld()
    {
        var fixture = TreasureScenario();
        await Create(fixture with { Settlements = [.. fixture.Settlements,
            new(30, "city.blank", null, 3, 1, 0, 100, 100, 0, []),
            new(31, "city.transfer", 1, 4, 1, 0, 100, 100, 0, [])] });
        var shared = await SharedDataEditorWorkspace.OpenAsync(Player);
        var founder = await shared.CreateOfficerAsync();
        var first = await shared.CreateOfficerAsync();
        var second = await shared.CreateOfficerAsync();
        await shared.SaveAsync();
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        editor.FoundForce(founder.Id, 30);
        int force = editor.Document.Forces.Single(f => f.LeaderId == founder.Id).Id;
        editor.DeployOfficers([first.Id, second.Id], 31, true);
        editor.TransferSettlement(31, force, 1);
        Assert.All(editor.Document.Officers.Where(o => o.Id == first.Id || o.Id == second.Id), o =>
        { Assert.Equal(1, o.OwnerId); Assert.Equal(1, o.SettlementId); });
        editor.SetTreasurePlacement(7001, new OfficerTreasurePlacement(first.Id));
        var before = editor.Document;
        Assert.Throws<InvalidDataException>(() => editor.WithdrawOfficers([second.Id, first.Id]));
        Assert.Same(before, editor.Document);
        editor.SetTreasurePlacement(7001, null);
        editor.WithdrawOfficers([first.Id, second.Id]);
        editor.DeployOfficers([first.Id, second.Id], 31, true);
        editor.SetForceOffice(force, second.Id, false);
        editor.SetRelation(force, 2, 84);
        editor.SetAlliance(new(1, force, [2, force], 18));
        editor.SetAttackRequest(force, new(force, 2, 1, 6));
        await editor.SaveAsync();
        var content = await ScenarioContentFiles.LoadAsync(Package, player: Player);
        var world = GameSession.Start(content.Scenario, 12).Snapshot;
        Assert.Equal(founder.Id, world.Corps.Single(c => c.IsRoot && c.OwnerId == force).LeaderId);
        Assert.Equal(force, world.Settlements.Single(s => s.Id == 31).OwnerId);
        Assert.Equal(second.Id, world.Forces.Single(f => f.Id == force).AdviserId);
        Assert.Equal(84, world.Relations.Single(r => r.FirstId == 2 && r.SecondId == force).Value);
        Assert.Equal(force, world.Simulation.Alliance!.LeaderForceId);
        Assert.Equal(1, Assert.Single(world.Simulation.AttackRequests).TargetSettlementId);

        editor.DeleteForce(force);
        await editor.SaveAsync();
        var after = GameSession.Start((await ScenarioContentFiles.LoadAsync(Package, player: Player)).Scenario, 12).Snapshot;
        Assert.DoesNotContain(after.Forces, f => f.Id == force);
        Assert.DoesNotContain(after.Corps, c => c.OwnerId == force);
        Assert.Null(after.Settlements.Single(s => s.Id == 31).OwnerId);
        var formerRuler = after.Officers.Single(o => o.Id == founder.Id);
        Assert.Equal(OfficerStatus.Free, formerRuler.Status);
        Assert.Equal(30, formerRuler.SettlementId);
        Assert.DoesNotContain(force, formerRuler.ForceLoyalties.Keys);
        Assert.Null(after.Simulation.Alliance);
        Assert.Empty(after.Simulation.AttackRequests);
        Assert.DoesNotContain(after.Relations, r => r.FirstId == force || r.SecondId == force);
    }

    [Fact]
    public async Task RulerSuccessionAllowsWithdrawingFounderAndReopeningScenario()
    {
        var fixture = G01ScenarioTests.Fixture();
        await Create(fixture with { Settlements = [.. fixture.Settlements, new(30, "city.blank", null, 3, 1, 0, 100, 100, 0, [])] });
        var shared = await SharedDataEditorWorkspace.OpenAsync(Player);
        var founder = await shared.CreateOfficerAsync();
        var successor = await shared.CreateOfficerAsync();
        await shared.SaveAsync();

        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        editor.FoundForce(founder.Id, 30);
        int forceId = editor.Document.Forces.Single(f => f.LeaderId == founder.Id).Id;
        Assert.Throws<InvalidDataException>(() => editor.SetForceOffice(forceId, null, true));
        editor.DeployOfficers([successor.Id], 30, true);
        editor.SetForceOffice(forceId, successor.Id, true);
        editor.WithdrawOfficers([founder.Id]);
        await editor.SaveAsync();

        var reopened = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        reopened.CheckDraft();
        var force = reopened.Document.Forces.Single(f => f.Id == forceId);
        Assert.Equal(successor.Id, force.LeaderId);
        Assert.Equal(successor.Name, reopened.Name(force));
        Assert.DoesNotContain(reopened.Document.Officers, o => o.Id == founder.Id);
        var content = await ScenarioContentFiles.LoadAsync(Package, player: Player);
        var view = GameSession.Start(content.Scenario, 12).View;
        Assert.Equal(successor.NameKey, view.Forces.Single(f => f.Id == forceId).NameKey);
    }

    [Fact]
    public async Task ValidationIdentifiesTheConflictingRecordAndRejectsPartialTransfers()
    {
        await Create();
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var valid = editor.Document;
        Assert.Throws<InvalidDataException>(() => editor.TransferSettlement(1, 2, null));
        Assert.Same(valid, editor.Document);
        editor.Update(valid with { Settlements = valid.Settlements.Select(s => s.Id == 1 ? s with { CorpsId = 2 } : s).ToArray() });
        Assert.Equal(("据点", 1), (editor.FindIssue()!.Page, editor.FindIssue()!.ObjectId));
        Assert.Throws<InvalidDataException>(editor.CheckDraft);
        editor.RestoreOpened();
        editor.SetForceOffice(1, 2, true);
        Assert.Equal(2, editor.Document.Information.Corps.Single(c => c.OwnerId == 1 && c.IsRoot).LeaderId);
        editor.CheckDraft();
    }

    [Fact]
    public async Task GarrisonEditsSynchronizeMoraleAndProtectStationedOfficersFromDormancy()
    {
        await Create();
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var draft = editor.Document;
        var conflict = Assert.Throws<InvalidDataException>(() => editor.SetSettlementDormancy(1, true));
        Assert.Contains(editor.OfficerName(1), conflict.Message);
        Assert.Same(draft, editor.Document);

        Assert.Equal(0, editor.SetSettlementSoldiers(1, 0).Morale);
        Assert.Throws<InvalidDataException>(() => editor.SetSettlementMorale(1, 30));
        Assert.Equal(70, editor.SetSettlementSoldiers(1, 120).Morale);
        editor.SetSettlementMorale(1, 45);
        editor.SetSettlementSoldiers(1, 100);
        await editor.SaveAsync();
        var reopened = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var garrison = reopened.Document.Settlements.Single(s => s.Id == 1);
        Assert.Equal((100u, 45), (garrison.Soldiers, garrison.Morale));
    }

    [Fact]
    public async Task OfficerLocationEditsReplaceTheOtherLocationAndProtectServingOfficers()
    {
        await Create(TreasureScenario());
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var draft = editor.Document;
        Assert.Throws<InvalidDataException>(() => editor.SetOfficerRegion(3, 701));
        Assert.Same(draft, editor.Document);

        editor.SetOfficerStatus(3, OfficerStatus.Free);
        editor.SetOfficerRegion(3, 701);
        var region = editor.Document.Officers.Single(o => o.Id == 3);
        Assert.Equal(((int?)null, (int?)701), (region.SettlementId, region.RegionId));
        editor.SetOfficerSettlement(3, 2);
        await editor.SaveAsync();
        var reopened = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var placed = reopened.Document.Officers.Single(o => o.Id == 3);
        Assert.Equal(((int?)2, (int?)null, (int?)null), (placed.SettlementId, placed.RegionId, placed.OwnerId));
    }

    [Fact]
    public async Task ServingOfficerChangesFactionOnlyTogetherWithAValidNewResidence()
    {
        await Create();
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var draft = editor.Document;
        Assert.Throws<InvalidDataException>(() => editor.SetOfficerAffiliation(2, 2));
        Assert.Throws<InvalidDataException>(() => editor.SetOfficerAffiliation(2, 2, 1));
        Assert.Throws<InvalidDataException>(() => editor.SetOfficerAffiliation(1, 2, 2));
        Assert.Same(draft, editor.Document);

        editor.SetOfficerAffiliation(2, 2, 2);
        await editor.SaveAsync();
        var reopened = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var stationed = reopened.Document.Officers.Single(o => o.Id == 2);
        Assert.Equal(((int?)2, (int?)2, OfficerStatus.Serving), (stationed.OwnerId, stationed.SettlementId, stationed.Status));
    }

    [Fact]
    public async Task ChangingAdviserStatusClearsTheAppointmentAndAllowsDormancy()
    {
        await Create();
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        editor.SetForceOffice(1, 2, ruler: false);
        var draft = editor.Document;
        Assert.Contains("军师", Assert.Throws<InvalidDataException>(() => editor.SetOfficerDormancy(2, true)).Message);
        Assert.Throws<InvalidDataException>(() => editor.SetOfficerStatus(1, OfficerStatus.Free));
        Assert.Same(draft, editor.Document);

        editor.SetOfficerStatus(2, OfficerStatus.Serving);
        editor.SetOfficerDormancy(2, true);
        await editor.SaveAsync();
        var reopened = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        Assert.Null(reopened.Document.Forces.Single(f => f.Id == 1).AdviserId);
        var officer = reopened.Document.Officers.Single(o => o.Id == 2);
        Assert.Equal(OfficerStatus.Serving, officer.Status);
        Assert.True(officer.IsDormant);
    }

    [Fact]
    public async Task SettlementTransferWarnsOfAffectedAttackRequestBeforeApplying()
    {
        var fixture = G01ScenarioTests.Fixture();
        await Create(fixture with { Settlements = [.. fixture.Settlements, new(30, "city.empty", null, 3, 1, 0, 100, 100, 0, [])] });
        var shared = await SharedDataEditorWorkspace.OpenAsync(Player);
        var founder = await shared.CreateOfficerAsync();
        await shared.SaveAsync();
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        editor.FoundForce(founder.Id, 30);
        int force = editor.Document.Forces.Single(f => f.LeaderId == founder.Id).Id;
        editor.SetAttackRequest(force, new(force, 2, 1, 6));

        Assert.Null(editor.SettlementTransferWarning(1, 1));
        string? warning = editor.SettlementTransferWarning(1, 2);
        Assert.NotNull(warning);
        Assert.Contains("攻打委托", warning);
        Assert.Contains(editor.Name(editor.Document.Forces.Single(f => f.Id == force)), warning);
        var draft = editor.Document;
        Assert.Equal(warning, Assert.Throws<InvalidDataException>(() => editor.TransferSettlement(1, 2, null)).Message);
        Assert.Same(draft, editor.Document);
    }

    [Fact]
    public async Task PortraitUsageIncludesSavedScenarioOverridesAndAdditionalOfficers()
    {
        await Create();
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var additional = OfficerDefaults.Create(7101) with { PortraitKey = "portrait/test-extra" };
        editor.Update(editor.Document with
        {
            Officers = editor.Document.Officers.Select(o => o.Id == 2 ? o with
                { Overrides = o.Overrides with { PortraitKey = new("portrait/test-override") } } : o).ToArray(),
            AdditionalOfficerDefaults = [additional]
        });
        await editor.SaveAsync();

        var usage = await PortraitUsage.ReadAsync(Player);
        Assert.Contains(usage, p => p.Key == "portrait/test-override" && p.Name.Contains(ScenarioId, StringComparison.Ordinal));
        Assert.Contains(usage, p => p.Key == "portrait/test-extra" && p.Name.Contains(ScenarioId, StringComparison.Ordinal));
    }

    [Fact]
    public async Task PlayerScenarioReachesSelectionFullContentAndNewGameWhileSharedDefaultsRemainInherited()
    {
        await Create();
        var workspace = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        byte[] baseline = await File.ReadAllBytesAsync(workspace.ScenarioPath);
        workspace.SetDescription("自制[剧本]", "自制简介");
        workspace.Update(workspace.Document with
        {
            Year = 200, Month = 6, Day = 11,
            Forces = workspace.Document.Forces.Select(f => f.Id == 1 ? f with { Trust = 700 } : f with { ColorCode = 3 }).ToArray(),
            Settlements = workspace.Document.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 23000, Population = 50000 } : s).ToArray(),
            Officers = workspace.Document.Officers.Select(o => o.Id == 2 ? o with { OwnerId = 2, SettlementId = 2 } : o).ToArray()
        });
        await workspace.SaveAsync();
        Assert.False(workspace.HasChanges);
        Assert.Equal(baseline, await File.ReadAllBytesAsync(workspace.ScenarioPath));
        var preview = await ScenarioContentFiles.LoadPreviewAsync(Package, player: Player);
        Assert.Equal((200, 6, "自制[剧本]", "自制简介"), (preview.Year, preview.Month, preview.Title, preview.Description));
        Assert.Equal("color-3", preview.CityColors[2]);
        var selection = await ScenarioContentFiles.LoadSelectionAsync(Package, player: Player);
        var full = await ScenarioContentFiles.LoadAsync(Package, player: Player);
        Assert.Equal(700, selection.Scenario.Forces.Single(f => f.Id == 1).Trust);
        Assert.Equal(23000u, full.Scenario.Settlements.Single(s => s.Id == 1).Soldiers);
        Assert.Equal(2, selection.Scenario.Officers.Single(o => o.State.Id == 2).State.OwnerId);
        Assert.Equal("自制[剧本]", selection.Text.Resolve(TextCatalog.ScenarioTitleKey));
        Assert.Equal("自制[剧本]", full.Text.Resolve(TextCatalog.ScenarioTitleKey));
        Assert.Equal(200, GameSession.Start(full.Scenario, 1).Snapshot.Clock.Year);

        string defaultsPath = Path.Combine(_root, "shared/officers.json");
        var defaults = await PackageFiles.ReadAsync<OfficerDefaultsCatalog>(defaultsPath);
        var changed = defaults with { Officers = defaults.Officers.Select(o => o.Id == 2 ? o with { War = 123 } : o).ToArray() };
        await AuthoringTestStorage.WriteJsonAsync(Player.Officers, PlayerOfficerFiles.Describe(defaults, changed));
        var inherited = await ScenarioContentFiles.LoadSelectionAsync(Package, player: Player);
        Assert.Equal(123, inherited.Scenario.Officers.Single(o => o.State.Id == 2).State.BaseAbilities.War);

        var reopened = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        Assert.Equal(200, reopened.Document.Year); Assert.False(reopened.HasChanges);
        reopened.Update(reopened.Document with { Month = 7 }); await reopened.SaveAsync();
        reopened.RestoreOpened(); Assert.Equal(6, reopened.Document.Month); Assert.True(reopened.HasChanges);
    }

    [Fact]
    public async Task SharedOfficerFollowsPlayerDataWhileSaveKeepsTheCurrentWorld()
    {
        var source = TreasureScenario();
        await Create(source with { Settlements = [..source.Settlements, new(30, "city.empty", null, 3, 1, 0, 100, 100, 0, [])] });
        var template = await ScenarioContentFiles.LoadAsync(Package, player: Player);
        var shared = await ScenarioDataFiles.LoadAsync(_root, await ScenarioContentFiles.ReadManifestAsync(Package));
        string secondPackage = Path.Combine(_root, "other");
        await ScenarioContentFiles.WriteAsync(secondPackage, template with { Scenario = template.Scenario with { ScenarioId = "other" },
            Preview = template.Preview! with { Id = "other" } }, resourceRoot: _root, sharedScenario: shared);
        var catalog = await ContentCatalogFiles.LoadAsync(_root, player: Player);
        await File.WriteAllTextAsync(Path.Combine(_root, "catalog.json"), JsonSerializer.Serialize(catalog with
            { Scenarios = [..catalog.Scenarios, new("other", "other")] }, PackageFiles.JsonOptions));
        var editor = await SharedDataEditorWorkspace.OpenAsync(Player);
        editor.SetContentSetId("lu-heng");
        var person = await editor.CreateOfficerAsync();
        editor.SetOfficer(person with { Surname = "陆", Name = "陆衡", War = 82, Biography = "原列传" });
        await editor.SaveAsync();

        var other = await ScenarioContentFiles.LoadAsync(secondPackage, player: Player);
        var opening = new NewGameDraft(other.Scenario, other.Text, other.IllustrationRoles);
        Assert.Contains(opening.Candidates, p => p.Id == person.Id);
        opening.SetForces([new(person.Id, 30)]);
        var otherSession = GameSession.Start(other.Scenario, 42, setup: opening.Setup);
        Assert.Contains(otherSession.Snapshot.Officers, p => p.Id == person.Id && p.Status == OfficerStatus.Ruler);
        var authored = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        authored.AddOfficer(person.Id);
        Assert.Throws<InvalidDataException>(() => authored.AddOfficer(person.Id));
        authored.Update(authored.Document with { Officers = authored.Document.Officers.Select(o => o.Id == person.Id
            ? o with { SettlementId = 1, Status = OfficerStatus.Serving, OwnerId = 1 } : o).ToArray() });
        authored.SetTreasurePlacement(7001, new OfficerTreasurePlacement(person.Id));
        await authored.SaveAsync();
        var content = await ScenarioContentFiles.LoadAsync(Package, player: Player);
        var draft = new NewGameDraft(content.Scenario, content.Text, content.IllustrationRoles);
        Assert.DoesNotContain(draft.Candidates, p => p.Id == person.Id);
        var session = GameSession.Start(content.Scenario, 73);
        Assert.Equal(person.Id, session.Snapshot.Treasures.Single(t => t.Id == 7001).HolderId);

        editor = await SharedDataEditorWorkspace.OpenAsync(Player);
        editor.SetOfficer(editor.GetOfficer(person.Id) with { War = 30, Biography = "新列传" });
        await editor.SaveAsync();
        var confiscate = new San9.Core.Simulation.ConfiscateTreasureCommand(Guid.NewGuid(), 1, 0, 7001);
        Assert.True(session.Execute(new("player"), confiscate).Submission.Accepted);
        var grant = new San9.Core.Simulation.GrantTreasureCommand(Guid.NewGuid(), 1, 1, 7001, 2);
        Assert.True(session.Execute(new("player"), grant).Submission.Accepted);
        var saved = San9.Application.Persistence.SaveService.Encode(session);

        var files = Directory.GetFiles(_root, "*", SearchOption.AllDirectories);
        var copy = Path.Combine(_root, "portable");
        foreach (var file in files)
        {
            var target = Path.Combine(copy, Path.GetRelativePath(_root, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        var portable = await ScenarioContentFiles.LoadAsync(Path.Combine(copy, "scenario"),
            player: new PlayerContentPaths(copy, _storage.UserRoot));
        var restored = San9.Application.Persistence.SaveService.Decode(saved, portable.Scenario);
        var officer = restored.View.Officers.Single(o => o.Id == person.Id);
        Assert.Equal("新列传", portable.Text.ResolveRich(officer.BiographyKey!));
        Assert.Equal(82, restored.Snapshot.Officers.Single(o => o.Id == person.Id).BaseAbilities.War);
        Assert.Equal(2, restored.Snapshot.Treasures.Single(t => t.Id == 7001).HolderId);
        var wrongSet = Assert.Throws<San9.Application.Persistence.SaveException>(() =>
            San9.Application.Persistence.SaveService.Decode(saved, portable.Scenario with { ContentSetId = "another" }));
        Assert.Equal(San9.Application.Persistence.SaveFailure.MissingContent, wrongSet.Failure);
    }

    [Fact]
    public async Task InvalidDraftAndUnavailablePublicationLockRetainDraftWithoutPublishingEitherFile()
    {
        await Create();
        var workspace = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        workspace.Update(workspace.Document with { Officers = workspace.Document.Officers.Select(o => o.Id == 2 ? o with { OwnerId = 999 } : o).ToArray() });
        await Assert.ThrowsAsync<InvalidDataException>(() => workspace.SaveAsync());
        Assert.True(workspace.HasChanges); Assert.False(File.Exists(workspace.PlayerScenarioPath)); Assert.False(File.Exists(workspace.PlayerManifestPath));
        workspace.RestoreOpened(); workspace.Update(workspace.Document with { Year = 200 });
        Directory.CreateDirectory(_storage.UserRoot);
        using (File.Open(Path.Combine(_storage.UserRoot, "content-edits.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            await Assert.ThrowsAsync<IOException>(() => workspace.SaveAsync());
        Assert.True(workspace.HasChanges); Assert.False(File.Exists(workspace.PlayerScenarioPath)); Assert.False(File.Exists(workspace.PlayerManifestPath));
        await workspace.SaveAsync(); Assert.False(workspace.HasChanges);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(workspace.PlayerManifestPath)!, "*.pending"));
    }

    [Fact]
    public async Task ChangesInsideValidatedDraftAreCheckedAgainAtSave()
    {
        await Create();
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        editor.SetForceOffice(1, 2, true);
        var forces = editor.Document.Forces;
        forces[0] = forces[0] with { LeaderId = null };
        await Assert.ThrowsAsync<InvalidDataException>(() => editor.SaveAsync());
        Assert.False(File.Exists(editor.PlayerScenarioPath));
    }

    [Fact]
    public async Task ConcurrentEditorAndNewSharedPlayerCopyAreDetectedBeforePublication()
    {
        await Create();
        var first = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var second = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        first.Update(first.Document with { Year = 200 }); await first.SaveAsync();
        second.Update(second.Document with { Year = 201 });
        await Assert.ThrowsAsync<InvalidDataException>(() => second.SaveAsync());
        Assert.True(second.HasChanges);
        Assert.Equal(200, (await ScenarioContentFiles.LoadPreviewAsync(Package, player: Player)).Year);
        var third = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        third.Update(third.Document with { Year = 202 });
        string path = Path.Combine(_root, "shared/definitions.json");
        var rules = await PackageFiles.ReadAsync<ScenarioDefinitions>(path);
        string overlay = Player.PlayerPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(overlay)!);
        await File.WriteAllBytesAsync(overlay, JsonSerializer.SerializeToUtf8Bytes(PlayerRuleFiles.Describe(rules, rules), ScenarioContentFiles.DataJsonOptions));
        await Assert.ThrowsAsync<InvalidDataException>(() => third.SaveAsync());
        Assert.True(third.HasChanges);
    }

    [Fact]
    public async Task CompleteDataRejectsUnknownFieldsIdentityAndMapEditsWithoutReplacingDraft()
    {
        await Create();
        var workspace = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var original = workspace.Document;
        var json = JsonNode.Parse(workspace.ExportJson())!;
        json["officers"]![0]!["misspelledField"] = 1;
        Assert.Throws<JsonException>(() => workspace.ApplyJson(json.ToJsonString()));
        Assert.Throws<InvalidDataException>(() => workspace.Update(original with { ScenarioId = "other" }));
        Assert.Throws<InvalidDataException>(() => workspace.Update(original with { Settlements = original.Settlements.Select(s => s with { X = s.X + 1 }).ToArray() }));
        Assert.Same(original, workspace.Document); Assert.False(workspace.HasChanges);
    }

    [Fact]
    public async Task SharedCatalogDeletionChecksReferencesIntroducedByPlayerScenario()
    {
        await Create();
        var shared = await SharedDataEditorWorkspace.OpenAsync(Player);
        var office = await shared.CreateOfficeAsync(); await shared.SaveAsync();
        var workspace = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        workspace.Update(workspace.Document with
        { Officers = workspace.Document.Officers.Select(o => o.Id == 2 ? o with { OfficeId = office.Id } : o).ToArray() });
        await workspace.SaveAsync();
        var reopened = await SharedDataEditorWorkspace.OpenAsync(Player);
        await Assert.ThrowsAsync<InvalidDataException>(() => reopened.DeleteOfficeAsync(office.Id));
        Assert.Contains(reopened.Offices, o => o.Id == office.Id);
    }

    [Fact]
    public async Task PreviewRebuildUpdatesTheBaseEntryAndPreservesPlayerDescription()
    {
        await Create();
        var workspace = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        workspace.SetDescription("玩家标题", "玩家简介"); await workspace.SaveAsync();
        var baseline = await ScenarioContentFiles.ReadManifestAsync(Package, usePlayerManifest: false);
        await ScenarioContentFiles.WritePreviewAsync(Package, baseline.Preview! with { Title = "重建标题" });
        Assert.Equal("重建标题", (await ScenarioContentFiles.ReadManifestAsync(Package, usePlayerManifest: false)).Preview!.Title);
        Assert.Equal("玩家标题", (await ScenarioContentFiles.LoadPreviewAsync(Package, player: Player)).Title);
    }

    [Fact]
    public async Task ForceTacticsFollowTheScenarioCatalogAndReachSelectionAndNewGame()
    {
        await Create(TacticScenario());
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        Assert.Equal([7000, 7002, 7005], editor.OfficerTacticChoices.Select(t => t.Rule.Id));
        editor.SetForceTactics(1, [7005]);
        editor.RestoreOpened();
        Assert.False(editor.HasChanges);
        var document = editor.Document;
        var catalog = ScenarioInformationCatalog.From(editor.Definitions.Information);
        var local = catalog with { Tactics = [new(7000, "强弩"), .. catalog.Tactics.Where(t => t.Id != 7000 && t.Id != 7005)] };
        editor.Update(document with { DefinitionOverrides = document.DefinitionOverrides with { Information = new(local) } });
        editor.ApplyJson(editor.ExportJson());
        Assert.Equal(["强弩", "楼船"], editor.OfficerTacticChoices.Select(t => t.Catalog.Name));
        var before = editor.Document;
        Assert.Throws<InvalidDataException>(() => editor.SetForceTactics(1, [7000, 7001]));
        Assert.Throws<InvalidDataException>(() => editor.SetForceTactics(1, [7005]));
        Assert.Same(before, editor.Document);
        editor.SetForceTactics(1, [7002, 7000, 7002]);
        editor.SetForceTactics(2, editor.OfficerTacticChoices.Select(t => t.Rule.Id));
        Assert.Equal<int>([7000, 7001, 7002, 7003, 7004], editor.Document.Forces.Single(f => f.Id == 2).ProvidedTactics);
        editor.SetForceTactics(2, []);
        await editor.SaveAsync();
        var reopened = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        Assert.Equal<int>([7000, 7002], reopened.Document.Forces.Single(f => f.Id == 1).ProvidedTactics);
        Assert.Equal<int>([7001, 7003, 7004], reopened.Document.Forces.Single(f => f.Id == 2).ProvidedTactics);
        var selection = await ScenarioContentFiles.LoadSelectionAsync(Package, player: Player);
        var preview = ScenarioForceSelection.Read(selection.Scenario, selection.Text, new Dictionary<string, string>());
        Assert.Equal("强弩、楼船", preview.Forces.Single(f => f.Id == 1).Tactics);
        var content = await ScenarioContentFiles.LoadAsync(Package, player: Player);
        var world = GameSession.Start(content.Scenario, 1).Snapshot;
        var force = world.Forces.Single(f => f.Id == 1);
        Assert.Equal<int>([7000, 7002], force.ProvidedTactics);
        var officer = world.Officers.Single(o => o.Id == 1);
        Assert.Empty(officer.LearnedTactics);
        Assert.Equal(TacticSource.Force, TacticAvailability.ForOfficer(officer, force, [], new([]))[7002]);
    }

    [Fact]
    public async Task NegativeYearsSurviveScenarioEditingAndSelection()
    {
        await Create(TacticScenario());
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        editor.Update(editor.Document with { Year = -221 });
        editor.SetOfficerAppearanceYear(2, -222);
        var copy = await editor.SaveAsAsync("负年份剧本", "纪年测试", editor.Preview.CategoryId);
        var reopened = await ScenarioEditorWorkspace.OpenAsync(Player, copy.Id);
        Assert.Equal(-221, reopened.Document.Year);
        Assert.Equal(-221, reopened.Preview.Year);
        Assert.Equal(-222, reopened.OfficerProfile(2).AppearanceYear);
    }

    [Fact]
    public async Task OfficerChangesStayLocalAndRestoreInheritanceWithoutTouchingEquipment()
    {
        var source = TacticScenario();
        await Create(source with
        {
            Officers = source.Officers.Select(o => o.State.Id == 2 ? o with
            { State = o.State with { LearnedTactics = [7000, 7003], EquippedTacticId = 7000, AppearanceYear = 180 } } : o).ToArray()
        });
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var baseline = editor.OfficerProfile(2);
        var abilities = new OfficerAbilities(92, baseline.Intelligence, 77, 89);
        editor.SetOfficerAbilities(2, abilities);
        editor.SetOfficerAppearanceYear(2, 192);
        editor.SetOfficerLearnedTactics(2, [7002, 7005]);
        editor.Update(editor.Document with
        {
            Officers = editor.Document.Officers.Select(o => o.Id == 2 ? o with { StatusStartYear = 185 } : o).ToArray()
        });
        Assert.Null(editor.Document.Officers.Single(o => o.Id == 2).Overrides.Intelligence);
        Assert.Throws<InvalidDataException>(() => editor.SetOfficerLearnedTactics(2, [7004]));
        Assert.Throws<InvalidDataException>(() => editor.SetOfficerAbilities(2, abilities with { War = -1 }));
        var copy = await editor.SaveAsAsync("武将差异副本", "独立测试", editor.Preview.CategoryId);
        var original = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        Assert.Equal(baseline.War, original.OfficerProfile(2).War);
        Assert.Equal(180, original.OfficerProfile(2).AppearanceYear);
        var reopened = await ScenarioEditorWorkspace.OpenAsync(Player, copy.Id);
        var catalog = await ContentCatalogFiles.LoadAsync(_root, player: Player);
        var package = PackageFiles.Resolve(_root, catalog.RequireScenario(copy.Id).Package);
        var scenario = (await ScenarioContentFiles.LoadAsync(package, player: Player)).Scenario;
        var person = GameSession.Start(scenario, 1).Snapshot.Officers.Single(o => o.Id == 2);
        Assert.Equal(abilities, person.BaseAbilities);
        Assert.Equal(185, person.StatusStartYear);
        Assert.Equal(192, person.AppearanceYear);
        Assert.Equal(7000, person.EquippedTacticId);
        Assert.Equal<int>([7002, 7003, 7005], person.LearnedTactics);
        reopened.SetOfficerAbilities(2, null);
        reopened.SetOfficerAppearanceYear(2, null);
        reopened.SetOfficerLearnedTactics(2, null);
        var restored = reopened.Document.Officers.Single(o => o.Id == 2);
        Assert.Null(restored.Overrides.War);
        Assert.Null(restored.Overrides.AppearanceYear);
        Assert.Null(restored.Overrides.LearnedTactics);
        Assert.Equal(185, restored.StatusStartYear);
        Assert.Equal(7000, restored.EquippedTacticId);
        Assert.Equal<int>([7000, 7003], reopened.OfficerProfile(2).LearnedTactics);
    }

    [Fact]
    public async Task ForceColorsCourtHistoryAndConditionalFormationGrantsReachNewGame()
    {
        var source = TacticScenario();
        FormationRule Formation(int id, TravelMode mode = TravelMode.Land) =>
            new(id, 10, 1, 10000, 5, new(1, 1), mode) { IsCommon = false };
        await Create(source with
        {
            Military = source.Military! with
            {
                Formations = [Formation(100) with { IsCommon = true }, Formation(101), Formation(102, TravelMode.Water),
                    Formation(103), Formation(104, TravelMode.Water), Formation(105)],
                ConstructionFormations = new(103, 104)
            },
            Information = source.Information with { Formations = [new(100, "通用"), new(101, "专属"), new(102, "专船"),
                new(103, "建设"), new(104, "建造船")] },
            Forces = [source.Forces[0] with { FormationGrants = [new(105, FormationGrantCondition.Always)] }, source.Forces[1]]
        });
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        Assert.Equal([101, 102], editor.FormationGrantChoices.Select(t => t.Rule.Id));
        foreach (int id in new[] { 100, 103, 104, 105, 999 })
            Assert.Throws<InvalidDataException>(() => editor.SetFormationGrant(1, id, FormationGrantCondition.Always));
        editor.SetFormationGrant(1, 101, FormationGrantCondition.Barbarian);
        editor.SetFormationGrant(1, 101, FormationGrantCondition.Always);
        editor.SetFormationGrant(1, 102, FormationGrantCondition.Barbarian);
        editor.SetFormationGrant(2, 102, FormationGrantCondition.Always);
        editor.SetFormationGrant(2, 102, null);
        editor.EditForce(1, f => f with { ColorCode = 17, HasDeposedEmperor = true });
        Assert.False(editor.Document.ImperialCourtEnded);
        editor.Update(editor.Document with { ImperialCourtEnded = true });
        await editor.SaveAsync();
        var preview = await ScenarioContentFiles.LoadPreviewAsync(Package, player: Player);
        Assert.Equal("color-17", preview.CityColors[1]);
        var scenario = (await ScenarioContentFiles.LoadAsync(Package, player: Player)).Scenario;
        var world = GameSession.Start(scenario, 1).Snapshot;
        Assert.True(world.Simulation.ImperialCourtEnded);
        var force = world.Forces.Single(f => f.Id == 1);
        Assert.True(force.HasDeposedEmperor);
        Assert.Equal(17, force.ColorCode);
        Assert.Equal([101, 102, 105], force.FormationGrants.Select(g => g.FormationId));
        Assert.Empty(world.Forces.Single(f => f.Id == 2).FormationGrants);
        var rules = new MilitaryRulebook(scenario.Military!);
        Assert.True(rules.CanSelectFormation(force, 101));
        Assert.False(rules.CanSelectFormation(force, 102));
        Assert.True(rules.CanSelectFormation(force with { IsBarbarian = true }, 102));
    }

    [Fact]
    public async Task SharedCityChangesReachSelectionAndWorldWhileCopiesKeepOnlyTheirOverrides()
    {
        await Create(TacticScenario());
        var shared = await SharedDataEditorWorkspace.OpenAsync(Player);
        var city = shared.GetCity(1);
        shared.SetCity(city with { MaxDurability = 99 });
        Assert.Contains("都市 1", (await Assert.ThrowsAsync<InvalidDataException>(() => shared.SaveAsync())).Message);
        shared.SetCity(city with { MaxDurability = 600, EnabledTacticIds = [7001] });
        Assert.Contains(shared.DirectoryEntries(), e => e.Page == "都市" && e.Id == 1 && e.Change == DraftChange.Edited);
        await shared.SaveAsync();

        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        Assert.Null(editor.Document.Settlements.Single(s => s.Id == 1).MaxDurability);
        Assert.Null(editor.Document.MilitaryPlaces.Single(p => p.Id == 1).EnabledTacticIds);
        Assert.Equal(600, editor.Settlement(1).MaxDurability);
        editor.EditSettlement(1, s => s with { MaxDurability = 800 });
        editor.SetCityTactic(1, 7001, false);
        var copy = await editor.SaveAsAsync("都市例外", "简介", editor.Preview.CategoryId);
        shared = await SharedDataEditorWorkspace.OpenAsync(Player);
        shared.SetCity(shared.GetCity(1) with { MaxDurability = 700, MerchantPresenceChance = 75 });
        await shared.SaveAsync();

        var selection = await ScenarioContentFiles.LoadSelectionAsync(Package, player: Player);
        Assert.Equal(700, selection.Scenario.Settlements.Single(s => s.Id == 1).MaxDurability);
        var original = (await ScenarioContentFiles.LoadAsync(Package, player: Player)).Scenario;
        var current = GameSession.Start(original, 1).Snapshot.Settlements.Single(s => s.Id == 1);
        Assert.Equal((100, 700, 75), (current.Durability, current.MaxDurability, current.MerchantPresenceChance));
        Assert.Equal(7001, Assert.Single(current.EnabledTacticIds));
        var catalog = await ContentCatalogFiles.LoadAsync(_root, player: Player);
        var package = PackageFiles.Resolve(_root, catalog.RequireScenario(copy.Id).Package);
        var copyState = (await ScenarioContentFiles.LoadAsync(package, player: Player)).Scenario;
        Assert.Empty(GameSession.Start(copyState, 1).Snapshot.Settlements.Single(s => s.Id == 1).EnabledTacticIds);
        var local = await ScenarioEditorWorkspace.OpenAsync(Player, copy.Id);
        Assert.Equal(800, local.Settlement(1).MaxDurability);
        Assert.Equal(75, local.Settlement(1).MerchantPresenceChance);
        Assert.Empty(local.Document.MilitaryPlaces.Single(p => p.Id == 1).EnabledTacticIds!.Value);
        local.RestoreSharedCity(1);
        Assert.Equal(700, local.Settlement(1).MaxDurability);
        Assert.Null(local.Document.MilitaryPlaces.Single(p => p.Id == 1).EnabledTacticIds);
    }

    [Fact]
    public async Task SettlementLimitsRejectLossAndRetainCurrentValuesOnSave()
    {
        await Create();
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var before = editor.Document;
        Assert.Throws<InvalidDataException>(() => editor.EditSettlement(1, s => s with { SoldierCapacity = 99 }));
        Assert.Throws<InvalidDataException>(() => editor.EditSettlement(1, s => s with { MaxDurability = 99 }));
        Assert.Throws<InvalidDataException>(() => editor.EditSettlement(1, s => s with { MaxCommerce = 299 }));
        Assert.Throws<InvalidDataException>(() => editor.EditSettlement(1, s => s with { MaxCultivation = 199 }));
        Assert.Throws<InvalidDataException>(() => editor.EditSettlement(1, s => s with { MerchantPresenceChance = 101 }));
        Assert.Same(before, editor.Document);
        editor.EditSettlement(1, s => s with { MaxCommerce = 2500, MaxCultivation = 4000, MaxDurability = 850,
            SoldierCapacity = 12000, MerchantPresenceChance = 100 });
        await editor.SaveAsync();
        var scenario = (await ScenarioContentFiles.LoadAsync(Package, player: Player)).Scenario;
        var city = GameSession.Start(scenario, 1).Snapshot.Settlements.Single(s => s.Id == 1);
        Assert.Equal((300, 200, 100, 100u), (city.Commerce, city.Cultivation, city.Durability, city.Soldiers));
        Assert.Equal((2500, 4000, 850, 12000u, 100), (city.MaxCommerce, city.MaxCultivation, city.MaxDurability,
            city.SoldierCapacity, city.MerchantPresenceChance));
    }

    [Fact]
    public async Task InvalidForceTacticIsRejectedWithoutReplacingDraft()
    {
        await Create();
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var before = editor.Document;
        var json = JsonNode.Parse(editor.ExportJson())!;
        json["forces"]![0]!["providedTactics"] = new JsonArray(999);
        Assert.Contains("999", Assert.Throws<InvalidDataException>(() => editor.ApplyJson(json.ToJsonString())).Message);
        Assert.Same(before, editor.Document);
        editor.Update(before with { Forces = [before.Forces[0] with { ProvidedTactics = [999] }, before.Forces[1]] });
        Assert.Equal("势力", editor.FindIssue()!.Page);
        await Assert.ThrowsAsync<InvalidDataException>(() => editor.SaveAsync());
        Assert.False(File.Exists(editor.PlayerScenarioPath));
    }

    [Theory]
    [InlineData("none")]
    [InlineData("officer")]
    [InlineData("region")]
    public async Task TreasurePlacementEditsReachNewGameAndPreserveOtherPlacements(string kind)
    {
        await Create(TreasureScenario());
        var workspace = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var untouched = workspace.Document.Information.TreasureStates.Where(t => t.Id != 7001).ToArray();
        TreasurePlacement? placement = kind switch
        {
            "officer" => new OfficerTreasurePlacement(1),
            "region" => new RegionTreasurePlacement(1),
            _ => null
        };
        workspace.SetTreasurePlacement(7001, placement);
        await workspace.SaveAsync();
        var reopened = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        Assert.Equal(placement, reopened.GetTreasurePlacement(7001));
        Assert.Equal(untouched, reopened.Document.Information.TreasureStates.Where(t => t.Id != 7001));
        var full = await ScenarioContentFiles.LoadAsync(Package, player: Player);
        Assert.Equal(placement, GameSession.Start(full.Scenario, 1).Snapshot.Treasures.SingleOrDefault(t => t.Id == 7001)?.Placement);
    }

    [Fact]
    public async Task TreasureEditingReplacesPlacementAndRejectsInvalidReferencesWithoutChangingDraft()
    {
        await Create(TreasureScenario());
        var workspace = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        workspace.SetTreasurePlacement(7001, null);
        workspace.SetTreasurePlacement(7003, new OfficerTreasurePlacement(1));
        workspace.SetTreasurePlacement(7003, new RegionTreasurePlacement(701));
        var draft = workspace.Document;
        Assert.Throws<InvalidDataException>(() => workspace.SetTreasurePlacement(90000, null));
        foreach (var invalid in new TreasurePlacement[] { new OfficerTreasurePlacement(999), new OfficerTreasurePlacement(6),
            new OfficerTreasurePlacement(-1), new RegionTreasurePlacement(999), new RegionTreasurePlacement(-1) })
        {
            Assert.Throws<InvalidDataException>(() => workspace.SetTreasurePlacement(7001, invalid));
            Assert.Same(draft, workspace.Document);
        }
        await workspace.SaveAsync();
        var reopened = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        Assert.Null(reopened.GetTreasurePlacement(7001));
        Assert.Equal(new RegionTreasurePlacement(701), reopened.GetTreasurePlacement(7003));
    }

    [Fact]
    public async Task TreasureFormAndCompleteDataShareOneDraftAndOpeningRestoreBaseline()
    {
        await Create(TreasureScenario());
        var workspace = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var original = workspace.GetTreasurePlacement(7001);
        workspace.SetTreasurePlacement(7001, new OfficerTreasurePlacement(2));
        var json = JsonNode.Parse(workspace.ExportJson())!;
        var treasure = json["information"]!["treasureStates"]!.AsArray().Single(t => t!["id"]!.GetValue<int>() == 7001)!;
        Assert.Equal(2, treasure["placement"]!["officerId"]!.GetValue<int>());
        treasure["placement"] = new JsonObject { ["kind"] = "region", ["regionId"] = 701 };
        workspace.ApplyJson(json.ToJsonString());
        Assert.Equal(new RegionTreasurePlacement(701), workspace.GetTreasurePlacement(7001));
        await workspace.SaveAsync();
        workspace.RestoreOpened();
        Assert.Equal(original, workspace.GetTreasurePlacement(7001)); Assert.True(workspace.HasChanges);
    }
}
