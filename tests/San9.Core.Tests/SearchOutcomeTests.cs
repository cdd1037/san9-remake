using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Core.Tests;

public sealed class SearchOutcomeTests
{
    private static SimulationEngine Engine(bool person, bool item, bool automatic = false, int politics = 500, ulong seed = 190,
        bool probeGrowth = false, ulong fundsSeed = 52, bool withAdviser = false)
    {
        var world = WorldState.Create(new(190, 1, 1), seed,
            [new(1, 0) { LeaderId = 1, AdviserId = withAdviser ? 4 : null }],
            [new(1, 1, 0, 100, 100, 0, 0, 0, 100, 0, 100)],
            [new(1, 1, 1, new(50, 50, 50, 50), false) { Status = OfficerStatus.Ruler },
             new(2, 1, 1, new(50, 50, politics, 50), false),
             new(3, null, null, new(50, 50, 50, 50), false) { Status = person ? OfficerStatus.Undiscovered : OfficerStatus.Dead,
                 RegionId = 30, ForceLoyalties = ImmutableDictionary<int, int>.Empty.Add(1, 40) },
             .. withAdviser ? new OfficerState[] { new(4, 1, 1, new(50, 115, politics, 50), false)
                 { Status = OfficerStatus.Strategist } } : []],
            treasures: item ? [new(10, new RegionTreasurePlacement(30))] : [],
            controls: [new("player", 1, automatic ? ControllerKind.Automatic : ControllerKind.Player)], corps: [new San9.Core.Domain.CorpsState(1, 1, 1, new(10000, 10000)) { IsRoot = true }]);
        if (probeGrowth)
        {
            var mutation = world.BeginMutation();
            mutation.SetSimulation(mutation.Simulation with { RandomStreams =
                [new("personnel-politics-growth", 52), new("personnel-search-funds", fundsSeed)] });
            world.Commit(mutation);
        }
        return new(world, EconomyRulebook.Empty, new([new(1, new(0, 0)), new(30, new(300, 0))]),
            item ? new([new(10, new(5, 0, 0, 0), 0)]) : TreasureRulebook.Empty);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BatchSearchClaimsOneTreasureOnlyOnce(bool automatic)
    {
        var engine = Engine(false, true, automatic, withAdviser: true);
        Assert.True(engine.Execute(new("player"),new SearchCommand(Guid.NewGuid(),1,0,[4,2],30)).Submission.Accepted);
        engine.EndControl(new("player"));
        var events = engine.AdvanceXun().Events;
        Assert.Equal(2,events.OfType<SearchResolvedEvent>().Count());
        var treasure = Assert.Single(events.OfType<SearchResolvedEvent>(),e => e.Result == SearchResultKind.Treasure);
        Assert.Equal(2,treasure.OfficerId);
        Assert.Equal(1,Assert.Single(engine.Snapshot.Treasures).HolderId);
    }

    private static SearchResolvedEvent Search(SimulationEngine engine)
    {
        Assert.True(engine.Execute(new("player"), new SearchCommand(Guid.NewGuid(), 1, 0, [2], 30)).Submission.Accepted);
        engine.EndControl(new("player"));
        List<DomainEvent> events = [.. engine.AdvanceXun().Events];
        if (engine.GetSearchRecruitmentPrompt() is { } prompt)
        {
            var result = engine.Execute(new("player"), new RespondDailyTaskCommand(Guid.NewGuid(), prompt.ForceId,
                engine.Snapshot.Simulation.NextSequence, prompt.TaskId, prompt.Step, false));
            Assert.True(result.Submission.Accepted);
            events.AddRange(result.Events);
        }
        return Assert.Single(events.OfType<SearchResolvedEvent>());
    }

    [Fact]
    public void DecliningDiscoveredPersonKeepsInterestAndDoesNotDrawRecruitmentOrLowerPriorityResults()
    {
        var engine = Engine(true, true);
        Assert.Equal(SearchResultKind.Person, Search(engine).Result);
        var person = engine.Snapshot.Officers.Single(p => p.Id == 3);
        Assert.Equal(OfficerStatus.Free, person.Status);
        Assert.Equal(60, person.LoyaltyTo(1));
        Assert.IsType<RegionTreasurePlacement>(Assert.Single(engine.Snapshot.Treasures).Placement);
        Assert.DoesNotContain(engine.Snapshot.Simulation.RandomStreams,
            s => s.Name is "personnel-search-recruitment" or "personnel-search-treasure" or "personnel-search-funds");
        Assert.Single(engine.Snapshot.Simulation.Tasks.Where(t => t.Kind == "personnel-return"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TreasurePrecedesMoneyAndBecomesUniqueRulerHoldingWithAbilityBonus(bool automatic)
    {
        var engine = Engine(false, true, automatic);
        var result = Search(engine);
        Assert.Equal(SearchResultKind.Treasure, result.Result);
        Assert.Equal(10, result.TreasureId);
        Assert.Equal(1, Assert.Single(engine.Snapshot.Treasures).HolderId);
        Assert.Equal(engine.Snapshot.Officers.Single(p => p.Id == 1).BaseAbilities.War + 5, engine.GetAbilities(engine.Snapshot)[1].War);
        Assert.DoesNotContain(engine.Snapshot.Simulation.RandomStreams, s => s.Name == "personnel-search-funds");
    }

    [Theory]
    [InlineData(true, AdviserOpinion.Unfavorable, SearchResultKind.Money)]
    [InlineData(false, AdviserOpinion.Favorable, SearchResultKind.Treasure)]
    public void DisablingComputerTreasureSearchUpdatesAdviceAndResultsByForce(bool automatic,
        AdviserOpinion expectedAdvice, SearchResultKind expectedResult)
    {
        var engine = Engine(false, true, automatic, withAdviser: true);
        AdviserOpinion Advice() => engine.GetPersonnelJourney(1, 2, 30, PersonnelJourneyKind.Search).Advice.Opinion;
        Assert.Equal(AdviserOpinion.Favorable, Advice());
        engine.ConfigureCompanion(engine.Companion with { ComputerTreasureSearchEnabled = false });
        Assert.Equal(expectedAdvice, Advice());
        Assert.Equal(expectedAdvice, engine.GetPersonnelAdvice(1, PersonnelJourneyKind.Search, [(2, 30)])[(2, 30)].Advice.Opinion);
        Assert.Equal(expectedResult, Search(engine).Result);
        if (automatic)
        {
            Assert.Equal(30, Assert.Single(engine.Snapshot.Treasures).RegionId);
            Assert.DoesNotContain(engine.Snapshot.Simulation.RandomStreams, s => s.Name == "personnel-search-treasure");
        }
    }

    [Fact]
    public void AutomaticSearchMissingTreasureCreditsFundsWithoutPoliticsGrowth()
    {
        // Politics 150 guarantees the funds check, but the treasure still needs a roll below 27.
        ulong seed = Enumerable.Range(0, 1000).Select(value => (ulong)value).First(value =>
            ConditionalRandom.Percentile(value, ConditionalRandomPurpose.SearchDiscovery, new(190, 1, 1), 2, 30) == 27);
        var engine = Engine(false, true, automatic: true, politics: 150, seed: seed);
        uint before = engine.Snapshot.Corps.Single(c => c.IsRoot).Treasury.Money;
        var result = Search(engine);
        Assert.Equal(SearchResultKind.Money, result.Result);
        Assert.True(result.Money > 0);
        Assert.Equal((long)before + result.Money - 1, engine.Snapshot.Corps.Single(c => c.IsRoot).Treasury.Money); // Normal xun salary remains payable.
        Assert.Null(Assert.Single(engine.Snapshot.Treasures).HolderId);
        Assert.DoesNotContain(engine.Snapshot.Simulation.RandomStreams, s => s.Name is "personnel-search-treasure" or "personnel-politics-growth");
    }

    [Fact]
    public void EmptySearchCanFinishWithoutRewardAndStillReturn()
    {
        var engine = Engine(false, false, politics: 1);
        uint before = engine.Snapshot.Corps.Single(c => c.IsRoot).Treasury.Money;
        Assert.Equal(SearchResultKind.None, Search(engine).Result);
        Assert.Equal(before - 1, engine.Snapshot.Corps.Single(c => c.IsRoot).Treasury.Money);
        Assert.Single(engine.Snapshot.Simulation.Tasks);
    }

    [Theory]
    [InlineData(SearchResultKind.Person, 99)]
    [InlineData(SearchResultKind.Treasure, 99)]
    [InlineData(SearchResultKind.Money, 99)]
    [InlineData(SearchResultKind.None, 99)]
    [InlineData(SearchResultKind.Person, 100)]
    [InlineData(SearchResultKind.Treasure, 120)]
    public void SearchPoliticsGrowthBelongsOnlyToPersonAndTreasureResults(SearchResultKind expected, int politics)
    {
        ulong seed = Enumerable.Range(0, 1000).Select(value => (ulong)value).First(value =>
            ConditionalRandom.Percentile(value, ConditionalRandomPurpose.SearchDiscovery, new(190, 1, 1), 2, 30) == 0);
        var engine = Engine(expected == SearchResultKind.Person, expected == SearchResultKind.Treasure,
            politics: politics, seed: seed, probeGrowth: true, fundsSeed: expected == SearchResultKind.None ? 18UL : 52UL);

        Assert.Equal(expected, Search(engine).Result);

        bool grows = politics < 100 && expected is SearchResultKind.Person or SearchResultKind.Treasure;
        Assert.Equal(grows ? 100 : politics, engine.Snapshot.Officers.Single(p => p.Id == 2).BaseAbilities.Politics);
        var random = new StableRandom(52);
        random.NextUInt64();
        Assert.Equal(grows ? random.State : 52UL,
            engine.Snapshot.Simulation.RandomStreams.Single(s => s.Name == "personnel-politics-growth").State);
        Assert.Equal(50, engine.Snapshot.Officers.Single(p => p.Id == 1).BaseAbilities.Politics);
    }
}
