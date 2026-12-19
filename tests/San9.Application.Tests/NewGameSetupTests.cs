using System.Collections.Immutable;
using San9.Application.Authoring;
using San9.Application.Persistence;
using San9.Application.Presentation;
using San9.Content.Authoring;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Tests;

namespace San9.Application.Tests;

public sealed class NewGameSetupTests
{
    [Theory]
    [InlineData(-13, false)]
    [InlineData(-14, true)]
    [InlineData(-89, true)]
    [InlineData(-90, false)]
    public void DeploymentAgeSkipsYearZero(int birth, bool eligible)
    {
        var source = Source() with { Year = 1, NaturalDeathsEnabled = true };
        Assert.Equal(eligible, NewGameComposer.CanDeploy(First with { BirthYear = birth }, source));
        Assert.Equal(eligible, NewGameComposer.CanDeploy(First with { BirthYear = 0, AgeAtScenarioStart = -birth }, source));
    }

    [Theory]
    [InlineData(true, 4)]
    [InlineData(false, null)]
    public void NewForceUsesTheUnrankedIdentityWithoutInferringAnInitialRank(bool marked, int? expected)
    {
        var source = Source();
        source = source with { Information = source.Information with
            { Ranks = source.Information.Ranks.Select(r => r with { IsUnranked = marked }).ToArray() } };
        var setup = NewGameSetup.Empty with
        {
            Forces = [new(First.Id, 1)]
        };
        var composed = NewGameComposer.Compose(source, setup);
        Assert.Equal(expected, composed.Scenario.Forces.Single(f => f.Id != 12).RankId);
    }

    private static readonly OfficerDefaults First = OfficerDefaults.Create(1001) with
        { Name = "新甲", Surname = "新", FlagGlyph = 42, BirthYear = 160, AppearanceYear = 180, War = 91, Intelligence = 92, Politics = 93, Leadership = 94, PortraitKey = "portrait.42" };
    private static readonly OfficerDefaults Second = OfficerDefaults.Create(1002) with
        { Name = "新乙", Surname = "新", FlagGlyph = 66, BirthYear = 175, AppearanceYear = 189, ParentId = First.Id, BloodlineId = First.Id };
    private static ScenarioInitialState Source() => new(ScenarioInitialState.CurrentSchemaVersion, "created-start", 190, 1, 1, 12,
        [new(12, "force.old", 5, 100) { LeaderId = 1000 }],
        [new(1, "city.empty", null, 0, 0, 8000, 100, 100, 0, [])
            { Kind = SettlementKind.City, Population = 100000, DraftPopulation = 20000, Commerce = 300, MaxCommerce = 1000, Cultivation = 600, MaxCultivation = 1000 },
         new(2, "city.old", 12, 1, 0, 10000, 100, 100, 50, []) { Kind = SettlementKind.City, CorpsId = 70 }],
        new() { [1] = "city.empty", [2] = "city.old" }, new() { [1] = 1, [2] = 2 })
    {
        OfficerCatalog = new[] { First, Second }.ToDictionary(p => p.Id),
        ForceEmergenceEnabled = false, ForceConsolidationEnabled = false, CityIndependenceEnabled = false,
        OfficeRequestsEnabled = false, NaturalDeathsEnabled = true, FreeOfficerMigrationEnabled = false,
        Officers = [new("officer.old", new(1000, 12, 2, new(50, 50, 50, 50), false)
            { Status = OfficerStatus.Ruler, BloodlineId = 9000 })],
        Information = new([new(4, "rank.none", 10000, 0, 0, 0) { IsUnranked = true }], [], [],
            [new(70, 12, 1000, new(10000, 100000)) { IsRoot = true }], [])
    };
    [Fact]
    public void OpeningAvailabilityTracksAssignmentsAndKeepsExistingForcesEditable()
    {
        var draft = Draft(First);
        var empty = new OpeningAvailability(OpeningRestriction.None, OpeningRestriction.None, 0, 1);
        var full = new OpeningAvailability(OpeningRestriction.None, OpeningRestriction.AlreadyDeployed, 1, 1);
        Assert.Equal(empty, OpeningAvailability.From(draft));
        draft.Deploy([First.Id], 1, false);
        Assert.Equal(full, OpeningAvailability.From(draft));
        draft.SetForces([new(First.Id, 1)]);
        Assert.Equal(full, OpeningAvailability.From(draft));
        Assert.Equal(0, draft.Setup.DeploymentCount);
        draft.SetForces([]);
        Assert.Equal(empty, OpeningAvailability.From(draft));
    }

    [Fact]
    public void TreasureDefaultsFollowDeploymentAndRespectScenarioPlacements()
    {
        var source = Source();
        TreasureDefinition Held(int id, int person) => new(id, $"宝物{id}", 11, 0, null)
            { DefaultPlacement = new OfficerTreasurePlacement(person) };
        source = source with { Information = source.Information with
        {
            Treasures = [Held(1, First.Id), Held(2, Second.Id), Held(3, Second.Id),
                new(4, "埋藏宝物", 11, 0, null) { DefaultPlacement = new RegionTreasurePlacement(1) }],
            TreasureStates = [new(3, new RegionTreasurePlacement(2))]
        } };
        var empty = GameSession.Start(source, 123).Snapshot.Treasures;
        Assert.Equal(new[] { 3, 4 }, empty.Select(t => t.Id).Order());
        var setup = NewGameSetup.Empty with { Placements = [new(Second.Id, 2, true)] };
        var session = GameSession.Start(source, 123, setup: setup);
        var placed = session.Snapshot.Treasures.ToDictionary(t => t.Id);
        Assert.False(placed.ContainsKey(1)); // First is loaded only as Second's dormant parent.
        Assert.Equal(Second.Id, placed[2].HolderId);
        Assert.Equal(2, placed[3].RegionId);
        Assert.Equal(1, placed[4].RegionId);
        var restored = SaveService.Decode(SaveService.Encode(session), source);
        Assert.Equal(session.Snapshot.Treasures, restored.Snapshot.Treasures.ToArray());
    }

    private static TextCatalog Text() => new(TextCatalog.CurrentSchemaVersion, new()
    {
        ["scenario.title"] = "测试", ["force.old"] = "旧势力", ["officer.old"] = "旧君主",
        ["city.empty"] = "空城", ["city.old"] = "旧城", ["rank.none"] = "无"
    });
    private static NewGameDraft Draft(params OfficerDefaults[] people) => new(Source() with { OfficerCatalog = people.ToDictionary(p => p.Id) },
        Text(), new Dictionary<string, string> { ["catalog-person-1000"] = "portrait.1" });

    [Fact]
    public void AuthoredTraitsRelativeAgeAndFamilySurviveSaveRoundTrip()
    {
        var person = First with { BirthYear = 0, AgeAtScenarioStart = 30, SuccessionPriority = 42,
            ForceFounderPriority = 37, TacticLinkBonus = 25, DuelAdvantages = DuelAdvantages.DominantAttack,
            PrefersConsolidationLeadership = true, AutomaticSurrenderAllowed = false, HasRecruitmentPoliticsBonus = true,
            BloodlineId = First.Id };
        var draft = Draft(person);
        draft.Deploy([person.Id], 2, true);
        var session = GameSession.Start(draft.Source, 123, setup: draft.Setup);
        var restored = SaveService.Decode(SaveService.Encode(session), draft.Source);
        var state = Assert.Single(restored.Snapshot.Officers, p => p.Id != 1000);
        Assert.Equal(160, state.BirthYear);
        Assert.Equal(person.Id, state.BloodlineId);
        Assert.Equal(42, state.SuccessionPriority);
        Assert.Equal(37, state.ForceFounderPriority);
        Assert.Equal(25, state.TacticLinkBonus);
        Assert.Equal(DuelAdvantages.DominantAttack, state.DuelAdvantages);
        Assert.True(state.PrefersConsolidationLeadership);
        Assert.False(state.AutomaticSurrenderAllowed);
        Assert.True(state.HasRecruitmentPoliticsBonus);
    }

    [Fact]
    public void ExplicitFamilyKeepsItsUndeployedRoot()
    {
        var root = First with { BloodlineId = First.Id };
        var child = Second with { ParentId = null, BloodlineId = root.Id };
        var draft = Draft(root, child);
        draft.Deploy([child.Id], 2, true);
        var composed = NewGameComposer.Compose(draft.Source, draft.Setup);
        var people = composed.Scenario.Officers.Where(p => p.State.Id != 1000).ToArray();
        Assert.Equal(2, people.Length);
        Assert.Single(people.Select(p => p.State.BloodlineId).Distinct());
        Assert.Single(people, p => p.State.IsDormant);
    }

    [Fact]
    public void CreatedForceFlagFollowsItsCurrentRulerWithCountryTitleTakingPriority()
    {
        var original = Source();
        var source = original with
        {
            Officers = [original.Officers[0] with { FlagGlyph = 77, State = original.Officers[0].State with { Surname = "新" } }],
            Information = original.Information with { CountryTitles = [new(new(5000, true, true, false, [], []), "title", 37)] }
        };
        var draft = new NewGameDraft(source with { OfficerCatalog = new[] { First, Second with { FlagGlyph = -1 } }.ToDictionary(p => p.Id) }, Text(), new Dictionary<string, string>());
        draft.SetForces([new(First.Id, 1)]); draft.Deploy([Second.Id], 1, true);
        var session = GameSession.Start(draft.Source, 123, playerForceIds: [13], setup: draft.Setup);
        var display = new StrategySnapshotSource(source, new ScenarioRules(source), session.Definitions);
        var force = session.Snapshot.Forces.Single(f => f.Id == 13);

        Assert.Equal(-1, session.View.Officers.Single(p => p.Id == 1002).FlagGlyph);
        Assert.Equal(42, display.Force(force, session.Snapshot).FlagGlyph);
        Assert.Equal(-1, display.Force(force with { LeaderId = 1002 }, session.Snapshot).FlagGlyph);
        Assert.Equal(-1, display.Force(force with { LeaderId = null }, session.Snapshot).FlagGlyph);
        Assert.Equal(37, display.Force(force with { LeaderId = 1002, CountryTitleId = 5000 }, session.Snapshot).FlagGlyph);
        var historical = session.Snapshot.Forces.Single(f => f.Id == 12);
        Assert.Equal(77, display.Force(historical, session.Snapshot).FlagGlyph);
        Assert.Equal(42, display.Force(historical with { LeaderId = 1001 }, session.Snapshot).FlagGlyph);
        Assert.Equal(-1, display.Force(historical with { LeaderId = 1002 }, session.Snapshot).FlagGlyph);
    }

    [Fact]
    public void OpeningCityQueriesReflectAssignmentsWithoutApplyingStartupOrMutatingTheDraft()
    {
        var draft = Draft(First, Second);
        draft.SetForces([new(First.Id, 1)]); draft.Deploy([Second.Id], 1, true);
        var before = draft.Setup;
        var catalog = new San9.Application.Presentation.OpeningCityCatalog(draft);
        Assert.Equal("新甲", catalog.Cell(1, "force").Text);
        Assert.Equal(2, catalog.Cell(1, "serving").Number);
        Assert.Equal(120000, catalog.Cell(1, "population").Number);
        Assert.Equal(20000, catalog.Cell(1, "draft").Number);
        Assert.Equal(8000, catalog.Cell(1, "soldiers").Number);
        Assert.Null(draft.Preview().PlayerForceId);
        Assert.Same(before, draft.Setup);
        Assert.Equal(8000u, draft.Source.Settlements[0].Soldiers);
        Assert.Null(draft.Source.Settlements[0].OwnerId);
    }

    [Theory]
    [InlineData(1, false, OfficerStatus.Free, null)]
    [InlineData(2, false, OfficerStatus.Free, null)]
    [InlineData(2, true, OfficerStatus.Serving, 12)]
    public void DeploymentPreservesExplicitAttributesAndCanBeUndone(int city, bool join, OfficerStatus status, int? owner)
    {
        var draft = Draft(First, Second);
        draft.Deploy([Second.Id], city, join);
        var result = draft.Compose();
        var person = result.Officers.Single(p => p.State.Id == Second.Id).State;
        Assert.Equal(status, person.Status); Assert.Equal(owner, person.OwnerId); Assert.Equal(city, person.SettlementId);
        Assert.Equal(First.Id, person.ParentId); Assert.Equal(First.Id, person.BloodlineId);
        Assert.True(result.Officers.Single(p => p.State.Id == First.Id).State.IsDormant);
        draft.CancelDeployment([Second.Id]);
        Assert.DoesNotContain(draft.Compose().Officers, p => p.State.Id == Second.Id);
        Assert.Equal(OfficerStatus.Ruler, draft.Source.Officers[0].State.Status);
        Assert.Null(draft.Source.Settlements[0].OwnerId);
    }

    [Fact]
    public void RandomAndManualDeploymentsShareCandidatesCountsAndCancellation()
    {
        var child = Second with { BirthYear = 189, AppearanceYear = 203 };
        var draft = Draft(First, child);
        draft.DeployRandomly([First.Id]);
        Assert.Equal(child.Id, Assert.Single(draft.DeploymentCandidates).Id);
        Assert.Equal(OpeningRestriction.None, OpeningAvailability.From(draft).Deploy);
        Assert.Throws<InvalidDataException>(() => draft.Deploy([First.Id, child.Id], 2, true));
        draft.DeployRandomly([child.Id]);
        Assert.Equal(2, draft.Setup.DeploymentCount);
        Assert.Empty(draft.DeploymentCandidates);
        Assert.Equal(OpeningRestriction.AlreadyDeployed, OpeningAvailability.From(draft).Deploy);
        Assert.All(draft.Compose().Officers.Where(o => o.State.Id != 1000), o => Assert.True(o.State.IsDormant));
        var restored = Draft(First, child);
        Assert.Empty(restored.RestoreOpeningChoices(draft));
        Assert.Equal([First.Id, child.Id], restored.Setup.AppearanceIds.ToArray());
        restored.CancelDeployment([First.Id]);
        Assert.Equal(First.Id, Assert.Single(restored.DeploymentCandidates).Id);
        restored.Deploy([First.Id], 2, true);
        Assert.Equal(child.Id, Assert.Single(restored.Setup.AppearanceIds));
        Assert.Equal(2, restored.Setup.DeploymentCount);
        Assert.True(restored.Setup.IsDeployed(child.Id));
        Assert.True(restored.Setup.IsDeployed(First.Id));
        Assert.Throws<InvalidDataException>(() => restored.DeployRandomly([First.Id]));
        var session = GameSession.Start(restored.Source, 123, setup: restored.Setup);
        var waiting = session.Snapshot.Officers.Single(o => o.Id == child.Id);
        Assert.Equal(OfficerStatus.NotAppeared, waiting.Status);
        Assert.Equal(2, waiting.SettlementId);
        Assert.Null(waiting.OwnerId);
        restored.CancelDeployment([First.Id, child.Id]);
        Assert.Equal(0, restored.Setup.DeploymentCount);
        Assert.Equal(2, restored.DeploymentCandidates.Count());
        Assert.DoesNotContain(restored.Compose().Officers, o => o.State.Id == child.Id);
        draft.SetForces([new(First.Id, 1)]);
        Assert.Equal(child.Id, Assert.Single(draft.Setup.AppearanceIds));
        Assert.Equal(new OpeningAvailability(OpeningRestriction.None, OpeningRestriction.AlreadyDeployed, 2, 2),
            OpeningAvailability.From(draft));
        var old = Draft(First with { BirthYear = 100 });
        Assert.Equal(0, OpeningAvailability.From(old).EligibleCount);
        Assert.Equal(OpeningRestriction.AppearanceAge, OpeningAvailability.From(old).Deploy);
        Assert.Throws<InvalidDataException>(() => old.DeployRandomly([First.Id]));
    }

    [Theory]
    [InlineData(GameMode.Historical)]
    [InlineData(GameMode.Fictional)]
    public void AppearanceFollowsParentsRegardlessOfIdWithoutJoiningTheirForce(GameMode mode)
    {
        var parent = Second with { ParentId = 1000, BloodlineId = 1000, BirthYear = 150 };
        var child = First with { ParentId = parent.Id, BloodlineId = 1000 };
        var draft = Draft(child, parent);
        draft.DeployRandomly([child.Id, parent.Id]);
        var session = GameSession.Start(draft.Source, 123, setup: draft.Setup, settings: new() { Mode = mode });
        foreach (int id in draft.Setup.AppearanceIds)
        {
            var person = session.Snapshot.Officers.Single(o => o.Id == id);
            Assert.False(person.IsDormant);
            Assert.Equal(OfficerStatus.Undiscovered, person.Status);
            Assert.Equal(2, person.SettlementId);
            Assert.Null(person.OwnerId);
        }
        StateAssert.Equal(session.Capture(), SaveService.Decode(SaveService.Encode(session), draft.Source).Capture());
    }

    [Fact]
    public void RandomAppearancesShareTheStartingPoolAndKeepTheirPlacesInFictionalMode()
    {
        var basis = Source();
        var people = Enumerable.Range(1100, 32).Select(id => OfficerDefaults.Create(id)).ToArray();
        var source = basis with
        {
            OfficerCatalog = people.ToDictionary(p => p.Id),
            Settlements = [.. basis.Settlements,
                basis.Settlements[0] with { Id = 3, Kind = SettlementKind.Facility },
                basis.Settlements[0] with { Id = 4, Kind = SettlementKind.Facility, CanHostPersons = false },
                basis.Settlements[0] with { Id = 5, IsDormant = true }],
            RegionCityIds = new() { [3] = 1, [4] = 1, [6] = 2, [7] = 5 },
            RegionNameKeys = Enumerable.Range(1, 7).ToDictionary(id => id, id => $"region.{id}"),
            UnbuiltPlaces = [new(6, new(1, 1)), new(7, new(2, 2))]
        };
        var setup = NewGameSetup.Empty with { AppearanceIds = people.Select(p => p.Id).ToImmutableArray() };
        var session = GameSession.Start(source, 123, setup: setup);
        var fictional = GameSession.Start(source, 123, setup: setup with { AppearanceIds = setup.AppearanceIds.Reverse().ToImmutableArray() },
            settings: new() { Mode = GameMode.Fictional });
        var actual = session.Snapshot.Officers.Where(o => o.Id >= 1100).OrderBy(o => o.Id).ToArray();
        Assert.Equal(people.Length, actual.Length);
        Assert.Equal(new int?[] { 1, 2, 3, 6 }, actual.Select(o => o.SettlementId ?? o.RegionId).Distinct().Order());
        Assert.All(actual, o =>
        {
            Assert.Equal(OfficerStatus.Undiscovered, o.Status);
            Assert.Null(o.OwnerId);
            Assert.Equal(o.SettlementId is null, o.RegionId == 6);
        });
        Assert.Equal(actual, fictional.Snapshot.Officers.Where(o => o.Id >= 1100).OrderBy(o => o.Id));
        StateAssert.Equal(session.Capture(), SaveService.Decode(SaveService.Encode(session), source).Capture());
    }

    [Fact]
    public void AppearanceRejectsUnresolvableChoicesWithoutChangingTheDraft()
    {
        var cycle = Draft(First with { ParentId = Second.Id }, Second);
        Assert.Throws<InvalidDataException>(() => cycle.DeployRandomly([First.Id, Second.Id]));
        Assert.Empty(cycle.Setup.AppearanceIds);
        var basis = Source();
        var empty = new NewGameDraft(basis with
        {
            Settlements = basis.Settlements.Select(s => s with { CanHostPersons = false }).ToArray()
        }, Text(), new Dictionary<string, string>());
        Assert.Throws<InvalidDataException>(() => empty.DeployRandomly([Second.Id]));
        Assert.Empty(empty.Setup.AppearanceIds);
    }

    [Fact]
    public void FuturePlacementUsesAnnualAppearanceWithoutPrematureService()
    {
        var draft = Draft(First with { AppearanceYear = 192 });
        draft.Deploy([First.Id], 2, true);
        var person = draft.Compose().Officers.Last().State;
        Assert.Equal(OfficerStatus.NotAppeared, person.Status); Assert.Null(person.OwnerId); Assert.Equal(2, person.SettlementId);
        Assert.False(person.IsDormant);
    }

    [Theory]
    [InlineData(1, 20, false)]
    [InlineData(189, 200, false)]
    [InlineData(220, 234, false)]
    [InlineData(1, 20, true)]
    [InlineData(220, 234, true)]
    public void AgelessScenariosAdmitOldYoungAndFuturePeopleImmediately(int birth, int appearance, bool ruler)
    {
        var source = Source() with { NaturalDeathsEnabled = false };
        var person = First with { BirthYear = birth, AppearanceYear = appearance, LifespanTier = 0 };
        var draft = new NewGameDraft(source with { OfficerCatalog = new[] { person }.ToDictionary(p => p.Id) }, Text(), new Dictionary<string, string>());
        Assert.True(NewGameComposer.CanDeploy(person, source));
        if (ruler) draft.SetForces([new(person.Id, 1)]); else draft.Deploy([person.Id], 2, true);
        var state = draft.Compose().Officers.Single(o => o.State.Id == 1001).State;
        Assert.Equal(ruler ? OfficerStatus.Ruler : OfficerStatus.Serving, state.Status);
        Assert.Equal(birth, state.BirthYear); Assert.Equal(appearance, state.AppearanceYear);
    }

    [Fact]
    public void AutomaticFoundedForceReceivesRecruitmentBeforeAdvancedDifficultyBonus()
    {
        var draft = Draft(First); draft.SetForces([new(First.Id, 1)]);
        var session = GameSession.Start(draft.Source, 123, playerForceIds: [12], setup: draft.Setup,
            settings: new NewGameSettings { Difficulty = GameDifficulty.Advanced, SoldierBonus = 3000, MoraleBonus = 20 });
        Assert.Equal(28000u, session.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers);
        Assert.Equal(70, session.Snapshot.Settlements.Single(s => s.Id == 1).Morale);
        Assert.Equal(18000u, session.Snapshot.Settlements.Single(s => s.Id == 1).DraftPopulation);
        Assert.Equal(10000u, session.Snapshot.Settlements.Single(s => s.Id == 2).Soldiers);
    }

    [Fact]
    public void CreatedForceIsSelectableAndStartsWithTreasuryAndOneRecruitmentBoost()
    {
        var draft = Draft(First, Second);
        draft.SetForces([new(First.Id, 1)]);
        draft.Deploy([Second.Id], 1, true);
        var scenario = draft.Compose();
        var force = scenario.Forces.Single(f => f.Id != 12);
        Assert.Equal(13, force.Id); Assert.Equal(100, force.Trust); Assert.Equal(4, force.RankId);
        Assert.Equal(0, force.ColorCode);
        var choice = draft.Selection().Forces.Single(f => f.Id == force.Id);
        Assert.Equal("新甲", choice.Name); Assert.Equal(2, choice.Officers); Assert.Equal("portrait.42", choice.Portrait);
        var session = GameSession.Start(draft.Source, 123, playerForceIds: [force.Id], setup: draft.Setup);
        Assert.Equal(force.Id, session.View.PlayerForceId);
        var city = session.Snapshot.Settlements.Single(s => s.Id == 1);
        Assert.Equal(15000u, city.Soldiers); Assert.Equal(18000u, city.DraftPopulation);
        Assert.Equal(50, city.Morale);
        var root = session.Snapshot.Corps.Single(c => c.OwnerId == force.Id);
        Assert.True(root.IsRoot); Assert.True(root.Treasury.Money >= 3000); Assert.True(root.Treasury.Food >= 30000);
        Assert.Equal(50, Assert.Single(scenario.Information.Relations).Value);
        Assert.Equal(50, scenario.Officers.Last().State.Loyalty);
        Assert.InRange(session.Snapshot.Officers.Single(p => p.Id == 1002).Loyalty, 95, 99);
    }

    [Theory]
    [InlineData(49)]
    [InlineData(0x1000000)]
    [InlineData(0x121b697)]
    [InlineData(0x1ffffff)]
    public void RecoloringKeepsPlayerAndMembersAndSurvivesPreviewRefreshAndSave(int code)
    {
        var draft = Draft(First, Second);
        draft.SetForces([new(First.Id, 1)]);
        draft.SetPlayerForces([13]);
        draft.Deploy([Second.Id], 1, true);
        draft.SetForces([new(First.Id, 1, code)]);
        Assert.Equal(13, Assert.Single(draft.PlayerForceIds));
        Assert.Equal(new OfficerPlacement(Second.Id, 1, true), Assert.Single(draft.Setup.Placements));
        Assert.Equal($"color-{code}", draft.Selection().CityColors[1]);

        var refreshed = Draft(First, Second);
        Assert.Empty(refreshed.RestoreOpeningChoices(draft));
        Assert.Equal(code, Assert.Single(refreshed.Setup.Forces).ColorCode);
        var session = GameSession.Start(refreshed.Source, 123, playerForceIds: refreshed.PlayerForceIds, setup: refreshed.Setup);
        Assert.Equal(code, session.View.Forces.Single(f => f.Id == 13).ColorCode);
        var loaded = SaveService.Decode(SaveService.Encode(session), refreshed.Source);
        Assert.Equal(code, loaded.View.Forces.Single(f => f.Id == 13).ColorCode);
        Assert.Equal(13, loaded.Snapshot.Officers.Single(p => p.Id == Second.Id).OwnerId);

        draft.SetForces([new(First.Id, 1)]);
        Assert.Equal("color-0", draft.Selection().CityColors[1]);
        Assert.Single(draft.Setup.Placements);
    }

    [Fact]
    public void ExhaustedPaletteProducesDistinctReproducibleRgbValues()
    {
        var used = Enumerable.Range(0, ForceColors.BuiltInCount).ToHashSet();
        int first = ForceColors.Next(used);
        Assert.True(ForceColors.IsRgb(first));
        Assert.Equal(first, ForceColors.Next(used.Reverse().ToHashSet()));
        used.Add(first);
        int second = ForceColors.Next(used);
        Assert.True(ForceColors.IsRgb(second));
        Assert.DoesNotContain(second, used);
        used.Remove(37);
        Assert.Equal(37, ForceColors.Next(used));
    }

    [Fact]
    public void AutomaticColorsReserveManualChoicesRegardlessOfFounderOrder()
    {
        var source = Source() with { Settlements = [..Source().Settlements,
            new(3, "city.empty", null, 2, 0, 0, 100, 100, 0, []) { Kind = SettlementKind.City }] };
        var draft = new NewGameDraft(source, Text(), new Dictionary<string, string>());
        draft.SetForces([new(First.Id, 1), new(Second.Id, 3, 0)]);
        Assert.Equal(1, draft.Compose().Forces.Single(f => f.LeaderId == First.Id).ColorCode);
        Assert.Equal(0, draft.Compose().Forces.Single(f => f.LeaderId == Second.Id).ColorCode);
        draft.SetForces([new(Second.Id, 3, 5), new(First.Id, 1, 5)]);
        Assert.All(draft.Compose().Forces, f => Assert.Equal(5, f.ColorCode));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(50)]
    [InlineData(51)]
    [InlineData(0xffffff)]
    [InlineData(0x2000000)]
    public void InvalidOrNeutralColorsDoNotChangeTheDraft(int code)
    {
        var draft = Draft(First);
        draft.SetForces([new(First.Id, 1, 7)]);
        Assert.Throws<InvalidDataException>(() => draft.SetForces([new(First.Id, 1, code)]));
        Assert.Equal(7, Assert.Single(draft.Setup.Forces).ColorCode);
    }

    [Fact]
    public void PromotionAndForceRemovalReleaseMembersAndPreserveOtherForceIdentities()
    {
        var source = Source() with { Settlements = [..Source().Settlements, new(3, "city.empty", null, 2, 0, 0, 100, 100, 0, []) { Kind = SettlementKind.City }] };
        var draft = new NewGameDraft(source, Text(), new Dictionary<string, string>());
        draft.Deploy([First.Id], 2, true);
        draft.SetForces([new(First.Id, 1), new(Second.Id, 3)]);
        Assert.Empty(draft.Setup.Placements);
        int remaining = draft.Compose().Forces.Single(f => f.LeaderId == 1002).Id;
        draft.SetForces([new(Second.Id, 3)]);
        Assert.Equal(remaining, draft.Compose().Forces.Single(f => f.LeaderId == 1002).Id);
        Assert.Null(draft.Compose().Settlements.Single(s => s.Id == 1).OwnerId);
        Assert.True(draft.Compose().Officers.Single(p => p.State.Id == 1001).State.IsDormant);
    }

    [Fact]
    public void RefreshKeepsLaterForcesAndPlacementsWhenAnEarlierFounderBecomesIneligible()
    {
        var source = Source();
        var secondFounder = Second with { ParentId = null, BloodlineId = Second.Id };
        var member = OfficerDefaults.Create(1003);
        var free = OfficerDefaults.Create(1004);
        source = source with
        {
            Settlements = [..source.Settlements, source.Settlements[0] with { Id = 3 }],
            OfficerCatalog = new[] { First, secondFounder, member, free }.ToDictionary(p => p.Id)
        };
        var previous = new NewGameDraft(source, Text(), new Dictionary<string, string>());
        previous.SetForces([new(First.Id, 1), new(Second.Id, 3)]);
        previous.SetPlayerForces([12, 14]);
        previous.Deploy([member.Id], 1, true);
        previous.Deploy([free.Id], 1, false);

        var revised = source with { OfficerCatalog = new[] { secondFounder, member, free }.ToDictionary(p => p.Id) };
        var refreshed = new NewGameDraft(revised, Text(), new Dictionary<string, string>());
        Assert.Equal([First.Id, member.Id], refreshed.RestoreOpeningChoices(previous));
        Assert.Equal(new CreatedForce(Second.Id, 3), Assert.Single(refreshed.Setup.Forces));
        Assert.Equal(new OfficerPlacement(free.Id, 1, false), Assert.Single(refreshed.Setup.Placements));
        Assert.Equal(new[] { 12, 13 }, refreshed.PlayerForceIds.ToArray());
    }

    [Fact]
    public void InvalidAssignmentsAreAtomicAndSourceReferencesAreValidated()
    {
        var draft = Draft(First, Second);
        var before = draft.Setup;
        Assert.Throws<InvalidDataException>(() => draft.SetForces([new(First.Id, 2)]));
        Assert.Throws<InvalidDataException>(() => draft.SetForces([new(First.Id, 1), new(Second.Id, 1)]));
        Assert.Throws<InvalidDataException>(() => draft.Deploy([99999], 1, false));
        Assert.Throws<InvalidDataException>(() => draft.Deploy([First.Id], 999, false));
        Assert.Same(before, draft.Setup);
        var invalid = Draft(First with { ParentId = 999 });
        Assert.Throws<InvalidDataException>(() => invalid.Deploy([First.Id], 1, false));
        var young = Draft(First with { BirthYear = 180, AppearanceYear = 195 });
        Assert.Throws<InvalidDataException>(() => young.SetForces([new(First.Id, 1)]));
    }

    [Theory]
    [InlineData(GameMode.Historical)]
    [InlineData(GameMode.Fictional)]
    public void SaveAndCommandScriptUseWorldStateAndLocalDefinitionsAgainstTheBaseScenario(GameMode mode)
    {
        var original = Source();
        var source = original with { Officers = [original.Officers[0] with
            { FlagGlyph = 42, State = original.Officers[0].State with { Surname = "新" } }] };
        var draft = new NewGameDraft(source, Text(), new Dictionary<string, string>());
        draft.SetForces([new(First.Id, 1)]); draft.Deploy([Second.Id], 1, true);
        var session = GameSession.Start(draft.Source, 123, playerForceIds: [13], setup: draft.Setup, settings: new() { Mode = mode });
        Assert.Equal(42, draft.Preview().Forces.Single(f => f.Id == 13).FlagGlyph);
        Assert.Equal(42, session.View.Forces.Single(f => f.Id == 13).FlagGlyph);
        foreach (var expected in draft.Compose().Officers.Where(p => p.State.Id != 1000).Select(p => p.State))
        {
            var initialized = session.Snapshot.Officers.Single(p => p.Id == expected.Id);
            Assert.Equal(expected with { ForceLoyalties = initialized.ForceLoyalties }, initialized);
            Assert.Equal(expected.LoyaltyTo(12), initialized.LoyaltyTo(12));
            Assert.InRange(initialized.Loyalty, initialized.Status == OfficerStatus.Ruler ? 100 : 95,
                initialized.Status == OfficerStatus.Ruler ? 100 : 99);
        }
        var initialCity = session.Snapshot.Settlements.Single(s => s.Id == 1);
        Assert.Equal(50, initialCity.Morale);
        var capture = session.Capture();
        session = GameSession.Restore(source, capture with { World = capture.World with {
            Settlements = capture.World.Settlements.Select(s => s.Id == 1 ? s with { Morale = 23 } : s).ToArray()
        } });
        byte[] save = SaveService.Encode(session);
        var changedContent = source with { Officers = [source.Officers[0] with { FlagGlyph = 99 }] };
        var restored = SaveService.Decode(save, changedContent);
        StateAssert.Equal(session.Capture(), restored.Capture());
        Assert.Equal(23, restored.Snapshot.Settlements.Single(s => s.Id == 1).Morale);
        Assert.Equal(42, restored.View.Forces.Single(f => f.Id == 13).FlagGlyph);
        Assert.Equal(42, restored.View.Officers.Single(p => p.Id == 1001).FlagGlyph);
        Assert.Equal(66, restored.View.Officers.Single(p => p.Id == 1002).FlagGlyph);
        Assert.Equal(new OfficerAbilities(91, 92, 93, 94), restored.Snapshot.Officers.Single(o => o.Id == 1001).BaseAbilities);
        var header = CommandLogService.CreateHeader(session);
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".jsonl");
        try
        {
            CommandLogService.Write(path, header, []);
            Assert.Null(CommandLogService.Replay(path, restored).FirstFailure);
            StateAssert.Equal(session.Capture(), restored.Capture());
            var wrong = GameSession.Start(source, 123);
            Assert.Throws<CommandLogException>(() => CommandLogService.Replay(path, wrong));
        }
        finally { File.Delete(path); }
        // A player load changes random streams but retains the startup definitions.
        var loaded = SaveService.Load(save, changedContent);
        Assert.Equal(42, loaded.View.Forces.Single(f => f.Id == 13).FlagGlyph);
        Assert.Equal(First.Name, loaded.Definitions.Officers[0].Name);
        var actual = session.AdvanceXun(); var next = restored.AdvanceXun();
        EventAssert.Equal(actual.Events, next.Events); StateAssert.Equal(session.Capture(), restored.Capture());
    }

    [Fact]
    public void TextCompositionKeepsNamesLiteralAndDoesNotChangeTheBaseCatalog()
    {
        const string biography = "[wave amp=50 freq=5]程家军[/wave]";
        var draft = Draft(First with { Name = "新[甲]", CourtesyName = "[乙]", Biography = biography });
        draft.Deploy([First.Id], 1, false);
        var text = draft.Composition.Definitions.AddText(draft.Text);
        var person = draft.Compose().Officers.Last();
        Assert.Equal("新[甲]", text.Resolve(person.NameKey));
        Assert.Equal("[乙]", text.Resolve(person.CourtesyNameKey!));
        Assert.Equal(biography, text.ResolveRich(person.BiographyKey!));
        var session = GameSession.Start(draft.Source, 7, setup: draft.Setup);
        Assert.Equal(biography, OfficerDetails.Read(session.View, text, person.State.Id).Biography);
        Assert.False(draft.Text.Entries.ContainsKey(person.NameKey));
        text.Validate();
    }

    [Fact]
    public void SaveContainsOnlyParticipatingDefinitionsAndRequiredAncestors()
    {
        var unrelated = Enumerable.Range(20000, 1000).Select(OfficerDefaults.Create).ToArray();
        var draft = Draft([First, Second, ..unrelated]);
        draft.Deploy([Second.Id], 2, true);
        var session = GameSession.Start(draft.Source, 7, setup: draft.Setup);
        var snapshot = session.Capture();
        Assert.Equal(2, snapshot.Definitions.Officers.Length);
        Assert.Equal(3, snapshot.World.Officers.Count);
        Assert.Equal(new[] { First.Id, Second.Id }, snapshot.Definitions.OfficerIds.ToArray());
        Assert.Contains(snapshot.World.Officers, p => p.Id == 1001 && p.IsDormant);
        using var json = System.Text.Json.JsonDocument.Parse(SaveService.Encode(session));
        var saved = json.RootElement.GetProperty("session");
        Assert.False(saved.TryGetProperty("setup", out _));
        var references = saved.GetProperty("definitions");
        Assert.False(references.TryGetProperty("officers", out _));
        Assert.Equal(new[] { First.Id, Second.Id }, references.GetProperty("officerIds").EnumerateArray().Select(p => p.GetInt32()));
        var small = Draft(First, Second);
        small.Deploy([Second.Id], 2, true);
        Assert.Equal(SaveService.Encode(GameSession.Start(small.Source, 7, setup: small.Setup)), SaveService.Encode(session));
    }

    [Fact]
    public void RestorationUsesTheCurrentWorldAndDoesNotReapplyStartupAssignmentsOrAbilities()
    {
        var draft = Draft(First, Second); draft.SetForces([new(First.Id, 1)]); draft.Deploy([Second.Id], 1, true);
        var original = GameSession.Start(draft.Source, 123, playerForceIds: [13], setup: draft.Setup).Capture();
        var changed = original with { World = original.World with
        {
            Officers = original.World.Officers.Select(p => p.Id == 1002 ? p with
            {
                OwnerId = 12, SettlementId = 2, BaseAbilities = new(133, 122, 111, 100), Affinity = 42,
                ForceLoyalties = p.ForceLoyalties.SetItem(12, 91)
            } : p).ToArray(),
            Corps = original.World.Corps.Select(c => c.OwnerId == 13 ? c with { Treasury = new(777, 888) } : c).ToArray()
        } };
        var restored = GameSession.Restore(Source(), changed);
        var changedProfile = Second with { War = 7, Biography = "更新后的列传" };
        var revised = Source() with { OfficerCatalog = new[] { First, changedProfile }.ToDictionary(p => p.Id) };
        var savedAgain = SaveService.Decode(SaveService.Encode(restored), revised);
        StateAssert.Equal(changed, savedAgain.Capture());
        var child = savedAgain.View.Officers.Single(p => p.Id == 1002);
        Assert.Equal(12, child.OwnerId); Assert.Equal(2, child.SettlementId); Assert.Equal(133, child.Abilities.War);
        Assert.Equal(777u, savedAgain.Snapshot.Corps.Single(c => c.OwnerId == 13).Treasury.Money);
        var text = savedAgain.Definitions.AddText(Text());
        Assert.Equal("新乙", text.Resolve(child.NameKey));
        Assert.Equal("更新后的列传", OfficerDetails.Read(savedAgain.View, text, Second.Id).Biography);
    }

    [Fact]
    public void SavedDefinitionsCannotOverrideBasePeopleOrOmitLiveIdentities()
    {
        var draft = Draft(First); draft.Deploy([First.Id], 2, false);
        var save = SaveService.Capture(GameSession.Start(draft.Source, 7, setup: draft.Setup));
        var collision = save with { Session = save.Session with { Definitions = save.Session.Definitions with
            { OfficerIds = [1000] } } };
        Assert.Equal(SaveFailure.InvalidState, Assert.Throws<SaveException>(() => SaveService.Load(collision, Source())).Failure);
        var absent = Source() with { OfficerCatalog = new Dictionary<int, OfficerDefaults>() };
        var absentError = Assert.Throws<SaveException>(() => SaveService.Load(save, absent));
        Assert.Equal(SaveFailure.MissingContent, absentError.Failure);
        Assert.Contains(First.Id.ToString(), absentError.Message);
        var missing = save with { Session = save.Session with { Definitions = SessionDefinitions.Empty } };
        Assert.Equal(SaveFailure.InvalidState, Assert.Throws<SaveException>(() => SaveService.Load(missing, Source())).Failure);
        var json = System.Text.Json.Nodes.JsonNode.Parse(SaveService.Encode(GameSession.Start(draft.Source, 7, setup: draft.Setup)))!;
        json["session"]!["definitions"]!["officerIds"]![0] = new System.Text.Json.Nodes.JsonObject();
        Assert.Equal(SaveFailure.InvalidFormat, Assert.Throws<SaveException>(() =>
            SaveService.Decode(System.Text.Encoding.UTF8.GetBytes(json.ToJsonString()), Source())).Failure);
    }
}
