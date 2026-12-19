using System.Collections.Immutable;
using San9.Application.Persistence;
using San9.Application.Presentation;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Application.Tests;

public sealed partial class MilitarySessionTests
{
    private static AdvanceXunResult AdvanceAcrossSave(GameSession session, ScenarioInitialState definition)
    {
        var restored = SaveService.Decode(SaveService.Encode(session), definition);
        var result = session.AdvanceXun();
        EventAssert.Equal(result.Events, restored.AdvanceXun().Events);
        StateAssert.Equal(session.Capture(), restored.Capture());
        return result;
    }

    private static void CompleteReturn(GameSession session, ScenarioInitialState definition)
    {
        Assert.Equal("personnel-return", Assert.Single(session.Snapshot.Simulation.Tasks).Kind);
        AdvanceAcrossSave(session, definition);
        Assert.Empty(session.Snapshot.Simulation.Tasks);
    }

    private static ScenarioInitialState DistantEnemy()
    {
        var basis = Fixture();
        return basis with
        {
            Forces = [basis.Forces[0], new(2, "enemy", 2, 100)],
            Settlements = [basis.Settlements[0], basis.Settlements[1] with
                { OwnerId = 2, X = 66 }],
            RegionNameKeys = new() { [1] = "origin", [2] = "destination" },
            RegionCityIds = new() { [1] = 1, [2] = 2 },
            CityConnections = [new(1, 2)],
            Information = basis.Information with { Corps = [..basis.Information.Corps, new(2, 2, null, new(10000, 10000)) { IsRoot = true }], Relations = [new(1, 2, 50)] },
            Military = basis.Military! with { Width = 200, TerrainIds = Enumerable.Repeat(0, 600).ToImmutableArray(),
                Places = [new(1, new(2, 7), new(1, 1)), new(2, new(332, 7), new(1, 1))] }
        };
    }

    [Fact]
    public void AlienateAdviceMissionSaveUseThePublicCommandPath()
    {
        var basis = Fixture();
        var definition = basis with
        {
            Forces = [basis.Forces[0], new(2, "enemy", 2, 100)],
            Settlements = [basis.Settlements[0], basis.Settlements[1] with { OwnerId = 2 }],
            Officers = [basis.Officers[0] with { State = basis.Officers[0].State with
                { BaseAbilities = new(70, 100, 70, 70) } },
                new("target", new OfficerState(2, 2, 2, new(70, 50, 70, 70), false)
                    { Righteousness = 5 }.WithLoyalty(2, 80))],
            Information = basis.Information with { Corps = [..basis.Information.Corps, new(2, 2, null, new(10000, 10000)) { IsRoot = true }], Relations = [new(1, 2, 50)] }
        };
        var session = GameSession.Start(definition, 42);
        var before = session.Capture();
        Assert.Equal(AdviserOpinion.NoAdviser, session.GetAlienateAdvice(1, 1, 2).Opinion);
        StateAssert.Equal(before, session.Capture());
        Assert.True(session.Execute(new("player"), new AlienateCommand(Guid.NewGuid(), 1, 0, 1, 2)).Submission.Accepted);
        Assert.Single(AdvanceAcrossSave(session, definition).Events.OfType<AlienateResolvedEvent>());
    }

    [Fact]
    public void GossipAdviceMissionSaveUseThePublicCommandPath()
    {
        var basis = Fixture();
        var definition = basis with
        {
            Forces = [basis.Forces[0] with { LeaderId = 1 },
                new ForceInitialState(2, "first-target", 2, 100) { LeaderId = 2, AdviserId = 3 },
                new ForceInitialState(3, "second-target", 3, 100) { LeaderId = 5 }],
            Settlements = [basis.Settlements[0], basis.Settlements[1] with { OwnerId = 2 },
                basis.Settlements[1] with { Id = 3, NameKey = "second-target", OwnerId = 3, X = 12 }],
            Officers = [basis.Officers[0] with { State = basis.Officers[0].State with
                { Status = OfficerStatus.Ruler, BaseAbilities = new(70, 100, 70, 70) } },
                new("first-ruler", new OfficerState(2, 2, 2, new(70, 40, 70, 70), false)
                    { Status = OfficerStatus.Ruler }),
                new("first-adviser", new OfficerState(3, 2, 2, new(70, 20, 70, 70), false)
                    { Status = OfficerStatus.Strategist }.WithLoyalty(2, 80)),
                new("first-officer", new OfficerState(4, 2, 2, new(70, 0, 70, 70), false).WithLoyalty(2, 20)),
                new("second-ruler", new OfficerState(5, 3, 3, new(70, 60, 70, 70), false)
                    { Status = OfficerStatus.Ruler })],
            Information = basis.Information with { Corps = [basis.Information.Corps[0] with { LeaderId = 1 }, new(2, 2, 2, new(10000, 10000)) { IsRoot = true }, new(3, 3, 5, new(10000, 10000)) { IsRoot = true }], Relations = [new(1, 2, 50), new(1, 3, 50), new(2, 3, 90)] },
            Military = basis.Military! with
            {
                Width = 20,
                TerrainIds = Enumerable.Repeat(0, 60).ToImmutableArray(),
                Places = [new(1, new(2, 7), new(1, 1)), new(2, new(37, 7), new(1, 1)),
                    new(3, new(62, 7), new(1, 1))]
            }
        };
        var session = GameSession.Start(definition, 42);
        var before = session.Capture();
        Assert.Equal(AdviserOpinion.NoAdviser, session.GetGossipAdvice(1, 1, 2, 3).Opinion);
        StateAssert.Equal(before, session.Capture());
        Assert.True(session.Execute(new("player"), new GossipCommand(Guid.NewGuid(), 1, 0, 1, 2, 3))
            .Submission.Accepted);
        Assert.Single(AdvanceAcrossSave(session, definition).Events.OfType<GossipResolvedEvent>());
    }

    [Fact]
    public void BurnAdviceAndBothJourneyLegsSurviveSave()
    {
        var basis = DistantEnemy();
        var definition = basis with
        {
            Settlements = [basis.Settlements[0], basis.Settlements[1] with { Durability = 300, MaxDurability = 300 }]
        };
        var session = GameSession.Start(definition, 42);
        var before = session.Capture();
        Assert.Equal(AdviserOpinion.NoAdviser, session.GetBurnAdvice(1, 1, 2).Opinion);
        StateAssert.Equal(before, session.Capture());
        Assert.True(session.Execute(new("player"), new BurnCommand(Guid.NewGuid(), 1, 0, 1, 2)).Submission.Accepted);
        session.AdvanceXun();
        Assert.Equal("strategy-burn", Assert.Single(session.Snapshot.Simulation.Tasks).Kind);
        Assert.Single(AdvanceAcrossSave(session, definition).Events.OfType<BurnResolvedEvent>());
        CompleteReturn(session, definition);
    }

    [Fact]
    public void SeizeAdviceAndBothJourneyLegsSurviveSave()
    {
        var basis = DistantEnemy();
        var definition = basis with
        {
            Officers = [basis.Officers[0] with { State = basis.Officers[0].State with { BaseAbilities = new(100, 70, 70, 70) } }]
        };
        var session = GameSession.Start(definition, 42);
        var before = session.Capture();
        Assert.Equal(AdviserOpinion.NoAdviser, session.GetSeizeAdvice(1, 1, 2).Opinion);
        StateAssert.Equal(before, session.Capture());
        Assert.True(session.Execute(new("player"), new SeizeCommand(Guid.NewGuid(), 1, 0, 1, 2)).Submission.Accepted);
        session.AdvanceXun();
        Assert.Equal("strategy-seize", Assert.Single(session.Snapshot.Simulation.Tasks).Kind);
        Assert.Single(AdvanceAcrossSave(session, definition).Events.OfType<SeizeResolvedEvent>());
        CompleteReturn(session, definition);
    }

    [Theory]
    [InlineData(UnitStrategyKind.Inspire)]
    [InlineData(UnitStrategyKind.Reinforce)]
    public void UnitStrategyCommandAdviceAndBothJourneyLegsSurviveSave(UnitStrategyKind strategy)
    {
        var basis = Fixture();
        var definition = basis with
        {
            RegionNameKeys = new() { [1] = "destination-region" },
            RegionCityIds = new() { [1] = 1 },
            Settlements = [basis.Settlements[0] with { Soldiers = 10000 }, basis.Settlements[1]],
            Officers = [basis.Officers[0] with { State = basis.Officers[0].State with { BaseAbilities = new(70, 230, 70, 230) } },
                new("commander", new(2, 1, null, new(70, 70, 70, 80), false) { UnitId = 10 })],
            Units = [new(10, 1, new(332, 7), 9500) { FormationId = 7, Morale = 70, CommanderId = 2, }],
            Military = basis.Military! with { Width = 200, TerrainIds = Enumerable.Repeat(0, 600).ToImmutableArray(),
                RegionIds = Enumerable.Repeat<int?>(1, 600).ToImmutableArray() }
        };
        var session = GameSession.Start(definition, 42);
        var before = session.Capture();
        Assert.Equal(AdviserOpinion.NoAdviser, session.GetUnitStrategyAdvice(1, 1, strategy, 10).Opinion);
        StateAssert.Equal(before, session.Capture());
        long RankedSoldiers() => StrategyOverview.Rankings(session.View).Single(c => c.Metric == ForceRankingMetric.Soldiers)
            .Leaders.Single(e => e.Force.Id == 1).Value;
        long soldiersBeforeDeparture = RankedSoldiers();
        Assert.True(session.Execute(new("player"), new UnitStrategyCommand(Guid.NewGuid(), 1, 0, 1, strategy, 10)).Submission.Accepted);
        Assert.Equal(soldiersBeforeDeparture, RankedSoldiers());
        session.AdvanceXun();
        Assert.Equal("unit-strategy", Assert.Single(session.Snapshot.Simulation.Tasks).Kind);
        var result = Assert.Single(AdvanceAcrossSave(session, definition).Events.OfType<UnitStrategyResolvedEvent>());
        Assert.True(result.Success);
        if (strategy == UnitStrategyKind.Reinforce)
            Assert.Equal(3000u - result.DeliveredSoldiers, Assert.Single(session.Snapshot.Simulation.Tasks).Reinforcements!.Soldiers);
        CompleteReturn(session, definition);
    }
}
