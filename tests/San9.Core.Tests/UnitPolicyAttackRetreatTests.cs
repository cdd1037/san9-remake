using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Core.Tests;

public sealed partial class UnitPolicyTests
{
    private static MilitaryRulebook RetreatMap(params int[] positions)
    {
        var basis = Rules();
        var posts = positions.Select((x, i) => basis.Places[2] with { Id = i + 3, Position = new(x, 12) });
        return new(new(20, 5, Enumerable.Repeat(0, 100).ToImmutableArray(), [new(0, 1, null)],
            basis.Formations.Values.ToImmutableArray(), [basis.Places[1], basis.Places[2], .. posts]));
    }

    [Theory]
    [InlineData("clear", 3)]
    [InlineData("player", 3)]
    [InlineData("player-full", 1)]
    [InlineData("field", 2)]
    [InlineData("corps", 2)]
    [InlineData("attacked", 3)]
    [InlineData("abandoned", 2)]
    [InlineData("transport", 2)]
    [InlineData("wounded", 2)]
    [InlineData("full", 2)]
    public void AttackRetreatPreservesServiceAndReportsActualDestination(string situation, int destination)
    {
        var world = World().BeginMutation();
        int id = situation is "player" or "player-full" ? 1 : 2;
        var original = world.Units[id] with
        {
            Morale = 10, Wounded = 200, Waypoint = new(50, 10),
            Policies = new(AutonomousRetreat: true),
            Order = situation == "field" ? new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = 1 }
                : new(MilitaryOrderKind.AttackSettlement, null, 3 - id)
        };
        world.Replace(original);
        world.AddSettlement(world.Settlements[id] with
        {
            Id = 3, CorpsId = situation == "corps" ? 9 : id, SoldierCapacity = situation == "player-full" ? 9999u : 10000u,
            Wounded = MilitaryRulebook.WoundedCapacity - 200
        });
        if (situation is "attacked" or "abandoned")
            world.Replace(world.Units[1] with { Order = new(MilitaryOrderKind.AttackSettlement, null, 3) });
        if (situation == "abandoned")
            world.Replace(world.Settlements[3] with { Soldiers = 0 });
        if (situation is "transport" or "wounded")
            world.AddUnit(new(3, 2, new(40, 10), situation == "transport" ? 1u : 0u)
            {
                FormationId = 1, Wounded = situation == "wounded" ? 1u : 0u,
                Order = new(situation == "transport" ? MilitaryOrderKind.Transport : MilitaryOrderKind.Return, null, 3)
            });
        if (situation == "full")
            foreach (int place in new[] { 2, 3 })
                world.Replace(world.Settlements[place] with { Soldiers = world.Settlements[place].SoldierCapacity });

        List<DomainEvent> events = [];
        MilitaryPolicies.ResolveRetreat(world, RetreatMap(32), events);
        var result = world.Units[id];
        Assert.Equal(new MilitaryOrder(MilitaryOrderKind.Return, null, destination), result.Order);
        Assert.Equal(original.ServicePlaceId, result.ServicePlaceId);
        Assert.Equal(original.FormationId, result.FormationId);
        Assert.Equal(original.Morale, result.Morale);
        Assert.Null(result.Waypoint);
        Assert.True(result.AutonomousReturn && result.PursuitResponsePending);
        Assert.Equal(destination, Assert.Single(events.OfType<UnitPolicyRespondedEvent>()).HomeId);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(2, false)]
    public void AutonomousRetreatChangesOnlyTheLandFormationOnce(int id, bool enoughRoom)
    {
        var world = World().BeginMutation();
        var basis = Rules();
        var siege = basis.Formations[1];
        var march = siege with { Id = 42, MovementBudget = 5, SoldierCapacity = enoughRoom ? 5000u : 4999u,
            Positions = [new(1, BattleRank.Rear)] };
        var ship = siege with { Id = 77, TravelMode = TravelMode.Water };
        var rules = new MilitaryRulebook(new(20, 5, Enumerable.Repeat(0, 100).ToImmutableArray(),
            [new(0, 1, 1)], [siege, march, ship], basis.Places.Values.ToImmutableArray()))
            { RetreatFormation = new(42, [1], TreasureRulebook.Empty) };
        var original = world.Units[id] with
        {
            Morale = 10, NavalFormationId = 77, Wounded = 200, PassiveEngagement = true,
            Policies = new(AutonomousRetreat: true), Order = new(MilitaryOrderKind.AttackSettlement, null, 3 - id)
        };
        world.Replace(original);
        List<DomainEvent> events = [];
        MilitaryPolicies.ResolveRetreat(world, rules, events);
        MilitaryPolicies.ResolveRetreat(world, rules, events);
        var result = world.Units[id];
        Assert.Equal(enoughRoom ? 42 : 1, result.FormationId);
        Assert.Equal(enoughRoom ? march.Positions[0] : siege.Positions[0], result.MemberPositions[original.CommanderId!.Value]);
        Assert.Equal(77, result.NavalFormationId);
        Assert.Equal(original.Wounded, result.Wounded);
        Assert.Equal(original.Morale, result.Morale);
        Assert.True(result.PassiveEngagement && result.AutonomousReturn && result.PursuitResponsePending);
        Assert.False(result.CommandedThisXun);
        Assert.Single(events.OfType<UnitPolicyRespondedEvent>());
        Assert.Equal(enoughRoom ? 1 : 0, events.OfType<UnitReformedEvent>().Count());
    }

    [Fact]
    public void AnInterceptorMustSeeTheApproachAndHaveTimeToReachIt()
    {
        var world = World().BeginMutation();
        var basis = Rules();
        var rules = new MilitaryRulebook(new(20, 5, Enumerable.Repeat(0, 100).ToImmutableArray(),
            [new(0, 1, null)], [basis.Formations[1] with { MovementBudget = 2, Vision = new(12, 90) }],
            basis.Places.Values.ToImmutableArray()));
        bool Intercepts(WorldDirection facing, int wait, int departure = 0)
        {
            world.Replace(world.Units[1] with { Position = new(22, 2), Facing = facing,
                Policies = new(AttackApproachingEnemies: true), DepartureDaysRemaining = wait });
            var routes = new MilitaryRouteQueryContext(world, rules);
            var hits = routes.Threats(2, 1, null, 5000, 2, [new(3, 2), new(4, 2)], 5, entering: false,
                departureDelay: departure);
            return hits.Any(t => !t.IsSettlement && t.Id == 1);
        }
        Assert.True(Intercepts(WorldDirection.South, 0));
        Assert.False(Intercepts(WorldDirection.North, 0));
        Assert.False(Intercepts(WorldDirection.South, 1));
        Assert.True(Intercepts(WorldDirection.South, 1, departure: 1));
        Assert.False(Intercepts(WorldDirection.South, 7, departure: 1));
    }

    [Fact]
    public void AttackRetreatPrefersASaferApproachButKeepsTheOnlyExit()
    {
        var world = World().BeginMutation();
        world.AddSettlement(world.Settlements[2] with { Id = 3 });
        world.Replace(world.Units[1] with { Position = new(62, 7) });
        world.Replace(world.Units[2] with { Position = new(47, 12) });
        var basis = RetreatMap(12);
        var rules = new MilitaryRulebook(new(20, 5, Enumerable.Repeat(0, 100).ToImmutableArray(),
            [new(0, 1, null)], [basis.Formations[1] with { MovementBudget = 5, Attack = new(6, false) }],
            [basis.Places[1], basis.Places[2] with { Position = new(77, 12) }, basis.Places[3]]));
        var routes = new MilitaryRouteQueryContext(world, rules);
        Assert.Equal(3, routes.AttackRetreat(world.Units[2], 2).Destination);
        Assert.Equal(2, routes.AttackRetreat(world.Units[2], 2, (p, _) => p.Id == 2).Destination);
        world.Replace(world.Units[1] with { DepartureDaysRemaining = 9 });
        Assert.Equal(2, new MilitaryRouteQueryContext(world, rules).AttackRetreat(world.Units[2], 2).Destination);
    }

    [Fact]
    public void RetreatAccountsForMovingAlongTheWallOnlyWhileEngaged()
    {
        var world = World().BeginMutation();
        world.Replace(world.Units[1] with { Position = new(2, 2), DepartureDaysRemaining = 9 });
        world.AddSettlement(world.Settlements[2] with { Id = 3 });
        var basis = RetreatMap(12);
        var rules = new MilitaryRulebook(new(20, 5, Enumerable.Repeat(0, 100).ToImmutableArray(),
            [new(0, 1, null)], [basis.Formations[1] with { MovementBudget = 5 }],
            [basis.Places[1] with { Position = new(37, 7), Footprint = new(15, 5) },
                basis.Places[2] with { Position = new(87, 12) }, basis.Places[3]]));
        var unit = world.Units[2] with { Position = new(47, 12), Order = new(MilitaryOrderKind.AttackSettlement, null, 1),
            ContactTarget = new(1, true) };
        world.Replace(unit);
        var routes = new MilitaryRouteQueryContext(world, rules);
        Assert.Equal(3, routes.AttackRetreat(unit, 2).Destination);
        Assert.Equal(2, routes.AttackRetreat(unit with { PassiveEngagement = true }, 2).Destination);
    }

    [Fact]
    public void SameDayPrefersHomeUnlessItIsUnderAttack()
    {
        var world = World().BeginMutation();
        world.AddSettlement(world.Settlements[2] with { Id = 3 });
        var basis = RetreatMap(42);
        var rules = new MilitaryRulebook(new(20, 5, Enumerable.Repeat(0, 100).ToImmutableArray(),
            [new(0, 1, null)], [basis.Formations[1] with { MovementBudget = 200 }],
            basis.Places.Values.ToImmutableArray()));
        var unit = world.Units[2];
        Assert.Equal(2, new MilitaryRouteQueryContext(world, rules).AttackRetreat(unit, 2).Destination);
        world.Replace(world.Units[1] with { Order = new(MilitaryOrderKind.AttackSettlement, null, 2) });
        Assert.Equal(3, new MilitaryRouteQueryContext(world, rules).AttackRetreat(unit, 2).Destination);
    }

    [Fact]
    public void ASecondReturnUsesTheRemainingCapacityAfterTheFirstOrder()
    {
        var world = World().BeginMutation();
        var rules = RetreatMap(32);
        world.AddSettlement(world.Settlements[2] with { Id = 3, SoldierCapacity = 10000 });
        var second = world.Units[2] with { Id = 3, Position = new(36, 10), CommanderId = null, MemberPositions = [] };
        world.AddUnit(second);
        Assert.Equal(3, new MilitaryRouteQueryContext(world, rules).AttackRetreat(second, 2).Destination);
        world.Replace(world.Units[2] with { Order = new(MilitaryOrderKind.Return, null, 3), AutonomousReturn = true });
        Assert.Equal(2, new MilitaryRouteQueryContext(world, rules).AttackRetreat(second, 2).Destination);
    }

    [Fact]
    public void RetreatChecksOnlyThreeNearbyPostsAndHomeAndUsesArrivalTime()
    {
        var world = World().BeginMutation();
        var rules = RetreatMap(32, 42, 52, 62, 72);
        for (int id = 3; id <= 7; id++) world.AddSettlement(world.Settlements[2] with { Id = id });
        var context = new MilitaryRouteQueryContext(world, rules);
        List<int> checkedPlaces = [];
        var choice = context.AttackRetreat(world.Units[2], 2, (place, _) =>
        {
            checkedPlaces.Add(place.Id);
            return place.Id != 3;
        });
        Assert.Equal([3, 4, 5, 2], checkedPlaces);
        Assert.Equal(4, choice.Searches);
        Assert.Equal(4, choice.Destination);
    }
}
