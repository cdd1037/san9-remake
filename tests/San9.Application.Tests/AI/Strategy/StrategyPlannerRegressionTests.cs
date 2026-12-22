using San9.Application.AI;
using San9.Application.AI.Planning;
using San9.Application.AI.Strategy;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests.AI.Strategy;

public sealed class StrategyPlannerRegressionTests
{
    private static ScenarioInitialState FourForces()
    {
        var basis = G01ScenarioTests.Fixture();
        return basis with
        {
            Forces = [.. basis.Forces, basis.Forces[1] with { Id = 3, LeaderId = 7, NameKey = "force.3" },
                basis.Forces[1] with { Id = 4, LeaderId = 8, NameKey = "force.4" }],
            Settlements = [.. basis.Settlements, basis.Settlements[1] with { Id = 3, OwnerId = 3, X = 3, NameKey = "city.3" },
                basis.Settlements[1] with { Id = 4, OwnerId = 4, X = 4, NameKey = "city.4" }],
            Officers = [.. basis.Officers,
                new("officer.7", new(7, 3, 3, new(50, 50, 50, 50), false) { Status = OfficerStatus.Ruler, BirthYear = 160 }),
                new("officer.8", new(8, 4, 4, new(50, 50, 50, 50), false) { Status = OfficerStatus.Ruler, BirthYear = 160 })],
            Information = basis.Information with { Corps = [.. basis.Information.Corps,
                new(3, 3, 7, new(100000, 100000)) { IsRoot = true }, new(4, 4, 8, new(100000, 100000)) { IsRoot = true }] }
        };
    }

    [Fact]
    public void DiplomacyRanksOnlyByPrestigeAndKeepsWorldOrderForTies()
    {
        var session = GameSession.Start(FourForces(), 190);
        var world = session.Snapshot;
        world = world with
        {
            Forces = world.Forces.Reverse().Select(f => f with { Trust = f.Id == 2 ? 90 : 50 }).ToArray(),
            Officers = world.Officers.Select(o => o.Id == 1 ? o with { BloodlineId = 2 } : o).ToArray(),
            Settlements = world.Settlements.Select(s => s with { Soldiers = s.OwnerId == 1 ? 90000u : 10000u }).ToArray()
        };
        var ranked = StrategyPlanner.PrepareGlobal(world, session.Ai);
        Assert.Equal(new[] { 2, 4, 3, 1 }, ranked.DiplomaticOrder);
    }

    [Theory]
    [InlineData(0, AiMode.NoFrontier, 0)]
    [InlineData(40, AiMode.TargetForce, 1)]
    [InlineData(60, AiMode.TargetForce, 1)]
    public void LowerRelationForceTriggersReevaluationWithoutBecomingAnAttackCandidate(int relation,
        AiMode expected, int expectedDraws)
    {
        var basis = FourForces();
        var content = basis with
        {
            Forces = basis.Forces.Select(f => f.Id == 3 ? f with { IsBarbarian = true } : f).ToArray(),
            Information = basis.Information with { Relations = [new(1, 2, 40), new(1, 3, relation), new(1, 4, 50)] }
        };
        var session = GameSession.Start(content, 190, playerForceController: ControllerKind.Automatic);
        var world = session.Snapshot;
        var state = session.Ai with { Corps = [new(1, AiMode.TargetForce, 2, null)] };
        state = state.Restore(world, content);
        Assert.True(StrategyPlanner.IsOpponent(world, 1, 2));
        Assert.False(StrategyPlanner.IsOpponent(world, 1, 3));
        var geography = new StrategicGeography(content, null, world);
        Assert.False(geography.Frontier(1, 1));
        int draws = 0;

        var result = StrategyPlanner.PrepareCorps(world, world.Corps.Single(c => c.Id == 1), state, geography,
            new AiRandom(maximum => { Assert.Equal(100, maximum); draws++; return 99; }));

        Assert.Equal(expected, result.Mode);
        Assert.Equal(expectedDraws, draws);
        Assert.Equal(expected == AiMode.TargetForce ? 2 : (int?)null, result.TargetForceId);
    }
}
