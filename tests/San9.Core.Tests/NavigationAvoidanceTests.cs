using System.Text.Json;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Core.Tests;

public sealed class NavigationAvoidanceTests
{
    private static BattlefieldMap Flat() => new(40, 40, new int[1600], [new(0, 10, null)]);

    [Theory]
    [InlineData(-1, -1)]
    [InlineData(-1, 1)]
    [InlineData(1, -1)]
    [InlineData(1, 1)]
    public void OverlappingAlliesDoNotCauseBackwardDeparture(int dx, int dy)
    {
        var map = Flat();
        var start = new WorldPosition(102, 102);
        var target = new MapOccupancy(new(102 + dx * 70, 102 + dy * 30), new(5, 25));
        var ally = new MapOccupancy(start, new(6, 6)) { Hard = false, Avoidance = NavigationAvoidance.Friendly };
        for (ulong seed = 0; seed < 16; seed++)
        {
            var move = map.Navigate(start, target, NavigationArrival.Range, new(6, 6),
                TravelMode.Land, [ally, ally], 40, randomSeed: seed, mobility: 9);
            Assert.Equal(4, dx * (move.Position.X - start.X) + dy * (move.Position.Y - start.Y));
            Assert.Equal(40, move.Spent);
        }
    }

    [Fact]
    public void EqualCostDepartureChoosesTheLessCrowdedLane()
    {
        var map = Flat();
        var target = new MapOccupancy(new(92, 92), new(1, 1));
        var ally = new MapOccupancy(new(98, 102), new(6, 6)) { Hard = false, Avoidance = NavigationAvoidance.Friendly };
        for (ulong seed = 0; seed < 16; seed++)
        {
            var step = map.Navigate(new(102, 102), target, NavigationArrival.Point, new(6, 6),
                TravelMode.Land, [ally], 40, randomSeed: seed);
            Assert.Equal(new(102, 98), step.Position);
            Assert.Equal(40, step.Spent);
        }
    }

    [Theory]
    [InlineData(NavigationAvoidance.Friendly, false)]
    [InlineData(NavigationAvoidance.Hostile, false)]
    [InlineData(NavigationAvoidance.Hostile, true)]
    [InlineData(NavigationAvoidance.Facility, true)]
    public void FormationPassesStationaryObstacleWithoutCycling(NavigationAvoidance type, bool hard)
    {
        var map = Flat();
        var target = new MapOccupancy(new(77, 47), new(15, 15)) { Hard = false };
        var blocker = new MapOccupancy(new(76, 61), new(10, 10)) { Hard = hard, Avoidance = type };
        foreach (int delta in new[] { -3, 0, 3 })
        {
            var position = new WorldPosition(76 + delta, 69);
            NavigationLookahead? stage = null;
            for (int day = 1; day <= 20; day++)
            {
                var step = map.Navigate(position, target, NavigationArrival.Region, new(6, 6), TravelMode.Land,
                    [target, blocker], 40, lookahead: stage, randomSeed: (ulong)day, mobility: 8);
                Assert.Equal(10 * step.Steps.Length, step.Spent);
                if (hard) Assert.All(step.Steps, p => Assert.False(new MapOccupancy(p, new(6, 6)).Overlaps(blocker)));
                position = step.Position;
                stage = step.Lookahead;
                if (step.Arrived) break;
            }
            Assert.True(target.Contains(position));
            Assert.Null(stage);
        }
    }

    [Fact]
    public void FormationGrowthAtTheAttackTargetDoesNotStartRecovery()
    {
        var target = new MapOccupancy(new(82, 47), new(5, 25));
        var ally = new MapOccupancy(new(90, 57), new(4, 4)) { Hard = false, Avoidance = NavigationAvoidance.Friendly };
        var step = Flat().Navigate(new(87, 47), target, NavigationArrival.Range, new(6, 6),
            TravelMode.Land, [target, ally], 40, continueApproach: true);
        Assert.Equal(target, step.Collision);
        Assert.Null(step.Lookahead);
        Assert.Empty(step.Steps);
    }

    [Fact]
    public void BlockedLaneKeepsContactAndRecoveringHistorySurvivesRestore()
    {
        var map = Flat();
        var wall = new MapOccupancy(new(50, 100), new(1, 200));
        var target = new MapOccupancy(new(60, 100), new(1, 1));
        var start = new WorldPosition(49, 100);
        NavigationStep Move(NavigationLookahead? stage, bool blocked) =>
            map.Navigate(start, target, NavigationArrival.Point, new(1, 1), TravelMode.Land,
                blocked ? [wall] : [], 40, lookahead: stage, mobility: 8);
        var stopped = Move(null, true);
        Assert.Equal(wall, stopped.Collision);
        Assert.Equal(start, stopped.Position);
        Assert.Equal(3, stopped.Lookahead?.RecoveryDays);
        var restored = JsonSerializer.Deserialize<NavigationLookahead>(JsonSerializer.Serialize(stopped.Lookahead));
        Assert.Equal(stopped.Lookahead, restored);
        var released = Move(restored, false);
        Assert.Equal(new(53, 100), released.Position);
        Assert.Equal(2, released.Lookahead?.RecoveryDays);
        Assert.Equal(Move(stopped.Lookahead, false).Steps.ToArray(), released.Steps.ToArray());
    }

    [Fact]
    public void FriendlyDelayAndSharedWaypointAffectOnlyApplicableQueries()
    {
        var rules = new MilitaryRulebook(new(40, 40, [.. new int[1600]], [new(0, 10, null)],
            [new(0, 40, 0, 100000, 1, new(6, 6), TravelMode.Land)], []));
        var mover = new UnitState(1, 1, new(102, 102), 1000)
            { FormationId = 0, Order = new(MilitaryOrderKind.Move, new(22, 72), null) };
        var other = mover with { Id = 2, Position = new(93, 98) };
        var delayed = mover with { Id = 3, DepartureDaysRemaining = 9 };
        var snapshot = new WorldSnapshot(new(190, 1, 1), new(new(190, 1, 1), 1)) { Units = [mover, other, delayed] };
        var query = new WorldQuery(snapshot);
        MapOccupancy Ally(UnitState u) => Assert.Single(query.MovementOccupancy(rules, 1, u.Policies, u.Id, null, u));
        Assert.Equal(2, Ally(mover).Object?.Id);
        Assert.True(Ally(mover).SharesDestination);
        Assert.False(Ally(mover with { Waypoint = new(72, 32) }).SharesDestination);
    }

    [Fact]
    public void LongStraightRouteNeedsOnlyTheCorridorAndSurvivesWorkspaceReuse()
    {
        var map = new BattlefieldMap(200, 200, new int[40000], [new(0, 10, null)]);
        var start = new WorldPosition(102, 102);
        var end = new WorldPosition(852, 102);
        using var d = new PathSearchDiagnostics();
        var result = map.FindRoute(start, end, new(6, 6), TravelMode.Land, []);
        Assert.Equal(151, d.Expanded);
        Assert.Equal(7500, result.Cost);
        Assert.All(result.Steps, p => Assert.Equal(start.Y, p.Y));
        var barrier = new MapOccupancy(new(452, 102), new(5, 5));
        var changed = map.FindRoute(start, end, new(6, 6), TravelMode.Land, [barrier]);
        Assert.DoesNotContain(barrier.Position, changed.Steps);
        Assert.Equal(result.Steps.ToArray(), map.FindRoute(start, end, new(6, 6), TravelMode.Land, []).Steps.ToArray());
    }
}
