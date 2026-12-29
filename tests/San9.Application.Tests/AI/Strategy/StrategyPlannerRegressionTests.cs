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
    public void ExpiredDirectionsCannotPersistAsAutonomousTargets()
    {
        var content = FourForces();
        var session = GameSession.Start(content, 190);
        var world = session.Snapshot;
        var corps = world.Corps.Single(c => c.Id == 1);
        var joint = world with { Simulation = world.Simulation with
            { Alliance = new(3, 1, [1, 4], 6), AttackRequests = [new(1, 4, 2, 2, 19)] } };
        AiCorpsState Prepare(WorldSnapshot snapshot, CorpsState command, AiState state) =>
            StrategyPlanner.PrepareCorps(snapshot, command, state, new(content, null, snapshot),
                new AiRandom(_ => throw new InvalidOperationException("No autonomous preference to retain.")));
        var delegated = Prepare(joint, corps with { Delegation = new DefeatForceDelegation(2) }, session.Ai);
        Assert.Equal(AiTargetSource.Delegation, delegated.Source);
        Assert.Equal(2, delegated.TargetForceId);
        var alliance = Prepare(joint, corps, session.Ai with { Corps = [delegated] });
        Assert.Equal(AiTargetSource.Alliance, alliance.Source);
        Assert.Equal(3, alliance.TargetForceId);
        var promised = joint with { Simulation = joint.Simulation with { Alliance = null } };
        Assert.Equal(new AiCorpsState(1), Prepare(promised, corps, session.Ai with { Corps = [alliance] }));
        Assert.Equal(new AiCorpsState(1), Prepare(world, corps, session.Ai with { Corps = [delegated] }));
    }

    [Fact]
    public void MissionOpponentsRespectDirectionProtectionAndLocalPriority()
    {
        var content = FourForces() with
        {
            CityConnections = [new(1, 3)],
            RegionCityIds = new() { [1] = 1, [3] = 3 },
            RegionNameKeys = new() { [1] = "one", [3] = "three" }
        };
        var world = GameSession.Start(content, 190).Snapshot;
        world = world with { Relations = [new(1, 2, 0), new(1, 3, 50), new(1, 4, 0)] };
        var corps = world.Corps.Single(c => c.Id == 1);
        int[] Choices(WorldSnapshot w, CorpsState c, AiCorpsState preference, bool requireBorder = false) =>
            StrategyPlanner.MissionOpponents(w, c, preference, new(content, null, w), requireBorder).ToArray();
        Assert.Equal(new[] { 3, 2, 4 }, Choices(world, corps, new(1)));
        Assert.Equal(new[] { 4, 3, 2 }, Choices(world, corps, new(1, 4)));
        Assert.Equal(new[] { 3 }, Choices(world, corps, new(1, 4), requireBorder: true));
        Assert.Equal(new[] { 4 }, Choices(world, corps with { Delegation = new DefeatForceDelegation(4) },
            new(1, 3), requireBorder: true));
        Assert.Equal(new[] { 2 }, Choices(world, corps with { Delegation = new CaptureSettlementDelegation(2) },
            new(1, 3), requireBorder: true));
        Assert.Equal(new[] { 2 }, Choices(world, corps with { Delegation = new CaptureSettlementDelegation(2) }, new(1, 3)));
        var protectedWorld = world with { Simulation = world.Simulation with
            { Alliance = new(2, 1, [1, 3], 6), AttackRequests = [new(1, 4, 2, 2, 19)] } };
        Assert.Equal(new[] { 2 }, Choices(protectedWorld, corps, new(1, 3)));
        Assert.Empty(Choices(protectedWorld, corps, new(1, 3), requireBorder: true));
        Assert.Empty(Choices(protectedWorld, corps with { Delegation = new DefeatForceDelegation(3) }, new(1, 2)));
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
    [InlineData(0, 99, null, 0)]
    [InlineData(40, 7, null, 1)]
    [InlineData(40, 8, 2, 1)]
    [InlineData(60, 99, 2, 1)]
    public void LowerRelationForceTriggersReevaluationWithoutBecomingAnAttackCandidate(int relation,
        int draw, int? expected, int expectedDraws)
    {
        var basis = FourForces();
        var content = basis with
        {
            Forces = basis.Forces.Select(f => f.Id == 3 ? f with { IsBarbarian = true } : f).ToArray(),
            Information = basis.Information with { Relations = [new(1, 2, 40), new(1, 3, relation), new(1, 4, 50)] }
        };
        var session = GameSession.Start(content, 190, playerForceController: ControllerKind.Automatic);
        var world = session.Snapshot;
        var state = session.Ai with { Corps = [new(1, 2)] };
        state = state.Restore(world, content);
        Assert.True(StrategyPlanner.IsOpponent(world, 1, 2));
        Assert.False(StrategyPlanner.IsOpponent(world, 1, 3));
        var geography = new StrategicGeography(content, null, world);
        Assert.False(geography.Frontier(1, 1));
        int draws = 0;

        var result = StrategyPlanner.PrepareCorps(world, world.Corps.Single(c => c.Id == 1), state, geography,
            new AiRandom(maximum => { Assert.Equal(100, maximum); draws++; return draw; }));

        Assert.Equal(expectedDraws, draws);
        Assert.Equal(expected, result.TargetForceId);
    }
}
