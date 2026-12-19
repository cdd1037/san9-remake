using San9.Application.AI.Military;
using San9.Application.AI.Military.Navigation;
using San9.Application.AI.Planning;
using San9.Core.Domain;
using DeployUnitCommand = San9.Core.Simulation.DeployUnitCommand;

namespace San9.Application.Tests.AI.Military;

public sealed class MilitaryNavigationTests
{
    [Fact]
    public void NewWorkResetsCountersAndReusesRoutesUntilOccupancyChanges()
    {
        var content = MilitaryScenario.Create();
        var definition = new ScenarioSessionDefinition(content);
        var engine = GameSession.EngineFactory(content)(definition.CreateWorld(190));
        var rules = definition.Rules.Military!;
        var planning = new TurnPlanningContext(content, rules);
        var forces = new CorpsForces(engine, content, rules, definition.Rules, planning, 1, null);
        var navigation = new MilitaryNavigation(forces, planning, definition.Rules);
        var source = engine.GetSettlement(1)!;
        var order = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, 2);
        Route? Query() => navigation.RouteFrom(source, 400, null, order);

        var first = Assert.IsType<Route>(Query());
        Assert.Same(first, Query());
        Assert.Equal(1, navigation.PathQueries);

        var world = engine.Snapshot;
        var paid = world with
        {
            Corps = world.Corps.Select(c => c.Id == 1 ? c with { Treasury = new(500, 1000) } : c).ToArray()
        };
        navigation.BeginWork();
        navigation.Invalidate(new(world, paid, 1));
        Assert.Same(first, Query());
        Assert.Equal(0, navigation.PathQueries);

        var command = new DeployUnitCommand(Guid.NewGuid(), 1, world.Simulation.NextSequence, 1, [1], 10000, 400, order)
            { ConfirmAttack = true };
        var deployment = engine.Execute(new("player"), command);
        Assert.True(deployment.Submission.Accepted, deployment.Submission.Rejection.ToString());
        navigation.Invalidate(new(world, engine.Snapshot, 1));
        Assert.NotSame(first, Query());
        Assert.Equal(1, navigation.PathQueries);
    }

    [Fact]
    public void SameTravelProfileCanStopAtDifferentSiegeRanges()
    {
        var basis = MilitaryScenario.Create();
        var map = basis.Military!;
        var siege = map.Formations[0] with { Id = 401, Attack = new(12, true) { RangedSiege = true } };
        var content = basis with { Military = map with { Formations = map.Formations.Add(siege) } };
        var definition = new ScenarioSessionDefinition(content);
        var engine = GameSession.EngineFactory(content)(definition.CreateWorld(190));
        var rules = definition.Rules.Military!;
        var planning = new TurnPlanningContext(content, rules);
        var forces = new CorpsForces(engine, content, rules, definition.Rules, planning, 1, null);
        var navigation = new MilitaryNavigation(forces, planning, definition.Rules);
        var source = engine.GetSettlement(1)!;
        var order = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, 2);

        Assert.Equal(6, navigation.RouteFrom(source, 400, null, order)?.Days);
        Assert.Equal(5, navigation.RouteFrom(source, 401, null, order)?.Days);
        Assert.Equal(1, navigation.PathQueries);
    }

    [Fact]
    public void RouteInputsDistinguishOfficerAvailabilityFromOwnershipAndDiplomacy()
    {
        var world = new ScenarioSessionDefinition(MilitaryScenario.Create()).CreateWorld(190).CreateSnapshot();
        var busy = world with { Officers = world.Officers.Select(o => o with { Acted = true }).ToArray() };
        var changes = new MilitaryChanges(world, busy, 1);
        Assert.True(changes.Holdings);
        Assert.False(changes.Routes);
        var transferred = world with
        {
            Corps = world.Corps.Select(c => c.Id == 1 ? c with { OwnerId = 2 } : c).ToArray()
        };
        Assert.True(new MilitaryChanges(world, transferred, 1).Routes);
        Assert.True(new MilitaryChanges(world, world with { Relations = [new(1, 2, 80)] }, 1).Routes);
    }
}
