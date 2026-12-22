using San9.Application.Authoring;
using San9.Application.Persistence;
using San9.Content.Authoring;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Tests;

namespace San9.Application.Tests;

public sealed class ScenarioShuffleTests
{
    private static SettlementInitialState Place(int id, int? owner, SettlementKind kind = SettlementKind.City) =>
        new(id, $"place.{id}", owner, id, 1, owner is null ? 0 : (uint)(1000 + id), 100, 100, owner is null ? 0 : 50, [])
            { Kind = kind, CorpsId = owner * 100, Population = (uint)(10000 + id) };

    private static OfficerInitialState Person(int id, int? owner, int place, OfficerStatus status = OfficerStatus.Serving,
        bool commander = false, int? office = null) =>
        new($"person.{id}", new(id, owner, place, new(60 + id, 80, 70, 55), false)
        {
            Status = status, IsCommander = commander, OfficeId = office,
            ForceLoyalties = System.Collections.Immutable.ImmutableDictionary<int, int>.Empty.Add(1, 97).Add(2, 73)
        });

    private static ScenarioInitialState Source() => new(ScenarioInitialState.CurrentSchemaVersion, "shuffle", 190, 1, 1, 1,
        [new(1, "force.1", 1, 100) { LeaderId = 1, AdviserId = 2 }, new(2, "force.2", 2, 100) { LeaderId = 10 }],
        [Place(10, 1), Place(11, 1), Place(20, 2), Place(21, 2), Place(30, null)],
        new() { [10] = "place.10", [11] = "place.11", [20] = "place.20", [21] = "place.21", [30] = "place.30" },
        new() { [10] = 10, [11] = 11, [20] = 20, [21] = 21, [30] = 30 })
    {
        CityConnections = [new(10, 11), new(11, 10), new(20, 21), new(21, 20)],
        Officers = [
            Person(1, 1, 11, OfficerStatus.Ruler), Person(2, 1, 11, OfficerStatus.Strategist),
            Person(3, 1, 10, commander: true), Person(4, 1, 10), Person(5, 1, 11, office: 8),
            Person(6, 1, 10), Person(7, 1, 11), Person(8, 1, 10), Person(9, 1, 11),
            Person(10, 2, 20, OfficerStatus.Ruler), Person(11, 2, 21, commander: true),
            Person(12, 2, 20), Person(13, null, 10, OfficerStatus.Free)
        ],
        Information = new([], [new(8, "office.8", 5000, 1)], [],
            [new(100, 1, 1, new(1000, 10000)) { IsRoot = true }, new(200, 2, 10, new(2000, 20000)) { IsRoot = true }], [])
    };

    private static OfficerState State(ScenarioInitialState scenario, int id) =>
        scenario.Officers.Single(o => o.State.Id == id).State;

    private static ScenarioInitialState Shuffle(ScenarioInitialState source, OpeningShuffle options) =>
        NewGameComposer.Compose(source, NewGameSetup.Empty with { Shuffle = options }).Scenario;

    [Fact]
    public void OriginalSizeShufflesPeopleAcrossSpecificCityAndFacilityPosts()
    {
        var source = Source();
        source = source with
        {
            Settlements = [.. source.Settlements, Place(90, 1, SettlementKind.Facility)],
            Officers = source.Officers.Select(o => o.State.Id == 5 ? Person(5, 1, 90, office: 8) : o).ToArray()
        };
        var result = Shuffle(source, new(false, OfficerShuffle.OriginalSize, 281, []));
        Assert.Equal(source.Settlements, result.Settlements);
        foreach (int id in new[] { 1, 2, 3, 10, 11, 13 }) Assert.Equal(State(source, id), State(result, id));
        static (int?, int?, int?) Post(OfficerInitialState o) => (o.State.OwnerId, o.State.SettlementId, o.State.OfficeId);
        Assert.Equal(source.Officers.Select(Post).Order(), result.Officers.Select(Post).Order());
        Assert.Equal(10, State(result, 5).SettlementId);
        var moved = State(result, 12);
        Assert.Equal((1, 90, 8), (moved.OwnerId, moved.SettlementId, moved.OfficeId));
        Assert.Equal(State(source, 12).BaseAbilities, moved.BaseAbilities);
        Assert.InRange(moved.Loyalty, 80, 100);
        Assert.Equal(source.DefaultLoyalty, moved.LoyaltyTo(2));
        Assert.Equal(source.Year, moved.StatusStartYear);
    }

    [Fact]
    public void EqualSizeCountsProtectedOfficersAndFillsLessPopulatedCitiesFirst()
    {
        var source = Source();
        var result = Shuffle(source, new(false, OfficerShuffle.EqualSize, 281, []));
        var serving = result.Officers.Select(o => o.State).Where(o => o.IsServing).ToArray();
        Assert.Equal(source.Officers.Select(o => o.State.Id).Order(), result.Officers.Select(o => o.State.Id).Order());
        Assert.Equal(6, serving.Count(o => o.OwnerId == 1));
        Assert.Equal(6, serving.Count(o => o.OwnerId == 2));
        Assert.Equal(3, serving.Count(o => o.SettlementId == 20));
        Assert.Equal(3, serving.Count(o => o.SettlementId == 21));
        Assert.All(serving.Where(o => o.OwnerId == 2), o => Assert.Null(o.OfficeId));
        Assert.Equal(1, Assert.Single(serving, o => o.OfficeId == 8).OwnerId);
        foreach (int id in new[] { 1, 2, 3, 10, 11, 13 }) Assert.Equal(State(source, id), State(result, id));
    }

    [Fact]
    public void FacilitiesFollowTheNewCityAndSurplusGarrisonsReturnToTheirOwner()
    {
        var source = Source();
        source = source with
        {
            Settlements = [.. source.Settlements, Place(90, 1, SettlementKind.Facility) with { Wounded = 8, Morale = 90 }],
            RegionNameKeys = new(source.RegionNameKeys) { [90] = "place.90" }, RegionCityIds = new(source.RegionCityIds) { [90] = 10 },
            Officers = [.. source.Officers, Person(14, 1, 90, commander: true)]
        };
        var result = Shuffle(source, new(true, OfficerShuffle.Off, 190, []));
        var sites = result.Settlements.ToDictionary(s => s.Id);
        var home = sites[State(result, 3).SettlementId!.Value];
        Assert.Equal(State(result, 3).SettlementId, State(result, 14).SettlementId);
        Assert.False(State(result, 14).IsCommander);
        Assert.Equal((2100u, 8u, 70), (home.Soldiers, home.Wounded, home.Morale));
        Assert.Equal(1011u, sites[State(result, 1).SettlementId!.Value].Soldiers);
        Assert.Equal((2, 200, 0u, 0), (sites[90].OwnerId, sites[90].CorpsId, sites[90].Soldiers, sites[90].Morale));
        Assert.Equal(State(source, 13), State(result, 13));
        Assert.Equal(source.Information.Corps, result.Information.Corps);
        foreach (var place in source.Settlements)
        {
            int? owner = place.OwnerId switch { 1 => 2, 2 => 1, _ => null };
            Assert.Equal((owner, owner * 100, place.Population),
                (sites[place.Id].OwnerId, sites[place.Id].CorpsId, sites[place.Id].Population));
        }
    }

    [Fact]
    public void UnequalForcesRedrawConnectedTerritoriesAndManualDeploymentUsesTheNewOwner()
    {
        var source = Source();
        var newcomer = OfficerDefaults.Create(1001) with { Name = "新甲", BirthYear = 160, AppearanceYear = 180 };
        source = source with
        {
            OfficerCatalog = new Dictionary<int, OfficerDefaults> { [newcomer.Id] = newcomer },
            Settlements = source.Settlements.Where(s => s.Id != 21).ToArray(),
            Officers = source.Officers.Where(o => o.State.SettlementId != 21).ToArray(),
            RegionCityIds = new() { [10] = 10, [11] = 11, [20] = 20, [30] = 30 },
            CityConnections = [new(10, 11), new(11, 10), new(11, 20), new(20, 11), new(20, 30), new(30, 20)]
        };
        var options = new OpeningShuffle(true, OfficerShuffle.Off, 281, []);
        var setup = NewGameSetup.Empty with { Shuffle = options, Placements = [new(newcomer.Id, 30, true)] };
        var result = NewGameComposer.Compose(source, setup).Scenario;
        var pair = result.Settlements.Where(s => s.OwnerId == 1).Select(s => s.Id).ToArray();
        Assert.Equal(2, pair.Length);
        Assert.Contains(new CityConnection(pair[0], pair[1]), source.CityConnections);
        Assert.Contains(20, pair);
        var single = Assert.Single(result.Settlements, s => s.OwnerId == 2);
        Assert.Equal(1020u, single.Soldiers);
        var empty = Assert.Single(result.Settlements, s => s.OwnerId is null);
        Assert.NotEqual(30, empty.Id);
        Assert.Null(empty.CorpsId);
        Assert.Equal((0u, 0u, 0), (empty.Soldiers, empty.Wounded, empty.Morale));
        Assert.Equal(result.Settlements.Single(s => s.Id == 30).OwnerId, State(result, newcomer.Id).OwnerId);
        Assert.Equal(30, State(result, newcomer.Id).SettlementId);

        var founded = NewGameComposer.Compose(source, NewGameSetup.Empty with
            { Shuffle = options, Forces = [new(newcomer.Id, empty.Id)] }).Scenario;
        Assert.Equal(result.Settlements.Where(s => s.Id != empty.Id), founded.Settlements.Where(s => s.Id != empty.Id));
        Assert.Equal(empty.Id, State(founded, newcomer.Id).SettlementId);
        Assert.Equal(OfficerStatus.Ruler, State(founded, newcomer.Id).Status);

        var alone = Shuffle(source, options with { FixedForceIds = [1] });
        Assert.Equal(30, State(alone, 10).SettlementId);
        Assert.Equal(source.Settlements.Where(s => s.OwnerId == 1), alone.Settlements.Where(s => s.OwnerId == 1));
        var blocked = Shuffle(source, options with { FixedForceIds = [2] });
        Assert.Equal(source.Settlements, blocked.Settlements);
        Assert.Equal(source.Officers, blocked.Officers);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void FixedBarbarianAndDormantForcesStayOutsideBothPools(bool pinned, bool barbarian, bool dormant)
    {
        var source = Source();
        source = source with
        {
            Forces = [.. source.Forces, new(3, "force.3", 3, 100) { LeaderId = 14, IsBarbarian = barbarian, IsDormant = dormant }],
            Settlements = [.. source.Settlements, Place(40, 3) with { IsDormant = dormant }, Place(41, 3) with { IsDormant = dormant },
                Place(90, 3, SettlementKind.Facility) with { IsDormant = dormant }],
            RegionNameKeys = new(source.RegionNameKeys) { [90] = "place.90" }, RegionCityIds = new(source.RegionCityIds) { [90] = 10 },
            Officers = [.. source.Officers, Person(14, 3, 40, OfficerStatus.Ruler), Person(15, 3, 41)],
            Information = source.Information with { Corps = [.. source.Information.Corps, new(300, 3, 14, new(500, 9000)) { IsRoot = true }] }
        };
        if (dormant) source = source with { Officers = source.Officers.Select(o => o.State.OwnerId == 3
            ? o with { State = o.State with { IsDormant = true } } : o).ToArray() };
        var result = Shuffle(source, new(true, OfficerShuffle.EqualSize, 281, pinned ? [3] : []));
        Assert.Contains(State(result, 1).SettlementId!.Value, new[] { 20, 21 });
        Assert.Equal(source.Settlements.Where(s => s.OwnerId == 3), result.Settlements.Where(s => s.OwnerId == 3));
        Assert.Equal(source.Officers.Where(o => o.State.OwnerId == 3), result.Officers.Where(o => o.State.OwnerId == 3));
    }

    [Fact]
    public void SeededPreviewSurvivesSelectionReorderingStartupAndSaveRestore()
    {
        var source = Source();
        var text = new TextCatalog(TextCatalog.CurrentSchemaVersion, new()
            { ["scenario.title"] = "重排", ["person.1"] = "甲", ["person.2"] = "乙", ["person.10"] = "丙" });
        var draft = new NewGameDraft(source, text, new Dictionary<string, string>());
        var options = new OpeningShuffle(true, OfficerShuffle.OriginalSize, 281, []);
        var preview = draft.WithShuffle(options);
        preview.SetPlayerForces([2]);
        var result = preview.Compose();
        Assert.Equal("color-2", preview.Selection().CityColors[11]);
        Assert.Equal(11, State(draft.Compose(), 1).SettlementId);
        Assert.Equal(source.Officers, preview.WithShuffle(OpeningShuffle.None).Compose().Officers);
        Assert.Equal(options, preview.Setup.Shuffle);
        var reordered = Shuffle(source with { Officers = source.Officers.Reverse().ToArray(),
            Settlements = source.Settlements.Reverse().ToArray(), Forces = source.Forces.Reverse().ToArray() }, options);
        static (int, int?, int?, int?, int) Assignment(OfficerState o) =>
            (o.Id, o.OwnerId, o.SettlementId, o.OfficeId, o.Loyalty);
        var expected = result.Officers.Select(o => Assignment(o.State)).Order().ToArray();
        Assert.Equal(expected, reordered.Officers.Select(o => Assignment(o.State)).Order());
        Assert.NotEqual(expected, Shuffle(source, options with { Seed = 190 }).Officers.Select(o => Assignment(o.State)).Order());
        var session = GameSession.Start(source, 42, playerForceIds: preview.PlayerForceIds, setup: preview.Setup);
        // Opening salaries may already have changed loyalty in the live snapshot.
        Assert.Equal(expected, session.InitialView.World.Officers.Select(Assignment).Order());
        Assert.Equal(2, session.View.PlayerForceId);
        var restored = SaveService.Decode(SaveService.Encode(session), source);
        StateAssert.Equal(session.Capture(), restored.Capture());
    }
}
