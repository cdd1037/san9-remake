using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Core.Tests;

public sealed class AttackNavigationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CloseContactPublishesBothEntrantsOnceAndKeepsOccurrenceContext(bool settlement)
    {
        var (world, rules) = Fixture(settlement);
        world.Replace(world.Units[0] with { Morale = 70 });
        var previous = world.Engagements(rules);
        world.Replace(world.Units[0] with { Position = new(60, 50) });
        List<DomainEvent> events = [];
        BattleContact.PublishEntries(world, rules, previous, events);
        Assert.Empty(events);
        previous = world.Engagements(rules);
        world.Replace(world.Units[0] with { Position = new(68, 50) });
        BattleContact.PublishEntries(world, rules, previous, events);
        var contacts = events.OfType<BattleContactStartedEvent>().ToArray();
        Assert.Equal(2, contacts.Length);
        Assert.Equal(new WorldPosition(68, 50), contacts[0].Participant.Position);
        Assert.Contains(contacts, c => c.Participant.IsSettlement == settlement && c.Participant.Id == (settlement ? 2 : 1));
        events.Clear();
        BattleContact.PublishEntries(world, rules, world.Engagements(rules), events);
        Assert.Empty(events);
        world.RemoveUnit(0);
        Assert.Equal(new WorldPosition(68, 50), contacts[0].Participant.Position);
    }

    private static (WorldMutation World, MilitaryRulebook Rules) Fixture(bool settlement = false, int unitSize = 1, int replyRange = 1,
        int wallLength = 1)
    {
        FormationRule Formation(int id, int range, Footprint shape) => new(id, 60, 0, 10000, 1, shape, TravelMode.Land)
        { Combat = new(10, 10, 10, 10, 50), Attack = new(range, true)
            { RangedSiege = id == 0, ElevationBonusPerLevel = id == 3 ? 5 : 0, MaximumElevationBonus = id == 3 ? 10 : 0 },
            Positions = FormationTestData.Layout([BattleRank.Front]) };
        var rules = new MilitaryRulebook(new(20, 20, new int[400].ToImmutableArray(), [new(0, 10, null)],
            [Formation(0, 10, new(1, 1)), Formation(1, replyRange, new(unitSize, unitSize)), Formation(2, 1, new(1, 100)), Formation(3, 20, new(1, 1))],
            [new(2, new(70, 50), new(1, wallLength)) { FacilityTypeId = 100, Combat = new(10, 10, 10, 10, 50), Attack = new(replyRange, false) },
             new(3, new(70, 80), new(1, 1)) { FacilityTypeId = 100 }])
        {
            Rockfall = new(5, 25), Elevations = Enumerable.Range(0, 400).Select(i => i % 20 < 13 ? 3 : 1).ToImmutableArray(),
            Facilities = [new(100, 0, 100, new(1, 1), 0, false, true, true, 10000, null, null, null, [])
                { Combat = new(10, 10, 10, 10, 50), Attack = new(1, false), InnateAttack = new(true, 0) }]
        });
        var order = settlement ? new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, 2) :
            new MilitaryOrder(MilitaryOrderKind.AttackUnit, null, null) { UnitId = 1 };
        var units = new List<UnitState>
        {
            new(0, 1, new(10, 50), 1000) { FormationId = 0, Order = order },
            new(9, 1, new(50, 50), 1000) { FormationId = 2 }
        };
        if (!settlement) units.Add(new(1, 2, new(70, 50), 1000) { FormationId = 1 });
        var world = WorldState.Create(new(190, 1, 1), 42, [new(1, 100), new(2, 100)],
            settlement ? [new(2, 2, 2000, 100, 100, 70, 0, 0, 100, 0, 100), new(3, null, 0, 100, 100, 70, 0, 0, 100, 0, 100)] : [],
            [], units, corps: [new(1, 1, null, new(0, 10000)) { IsRoot = true }, new(2, 2, null, new(0, 10000)) { IsRoot = true }]);
        return (world.BeginMutation(), rules);
    }

    private static (WorldMutation World, MilitaryRulebook Rules) Pursuit(WorldPosition start, int size = 5, bool engage = false)
    {
        var (world, rules) = Fixture(unitSize: size);
        world.Replace(world.Units[0] with { FormationId = 1, Position = start, Policies = new(engage) });
        world.Replace(world.Units[1] with { Policies = new(!engage) });
        return (world, rules);
    }

    private static NavigationStep Advance(WorldMutation world, MilitaryRulebook rules, int? budget = null)
    {
        var unit = world.Units[0];
        var step = MilitaryNavigation.Advance(world, unit, unit.Id, rules, budget ?? MilitaryNavigation.Budget(unit, rules));
        world.AdvanceNavigation(unit.Id, step);
        return step.Navigation;
    }

    [Theory]
    [InlineData(20, 50, 8)]
    [InlineData(70, 10, 5)]
    public void SiegeTimeEndsAtTheApproachedFaceOfTheGate(int x, int y, int days)
    {
        var (world, rules) = Fixture(true, unitSize: 6, wallLength: 25);
        world.RemoveUnit(9);
        var unit = world.Units[0] with { FormationId = 1, Position = new(x, y) };
        world.Replace(unit);
        var snapshot = world.CapturePresentation();
        var route = new MilitaryRouteQueryContext(snapshot, rules).Estimate(unit, unit.Id);
        Assert.Equal(days, route.Days);
        // The wall can steer the approach to either corner of the same face.
        var last = route.Cells[^1];
        if (x < 70) Assert.Equal(67 / MapCoordinates.UnitsPerCell, last.X);
        else Assert.Equal(35 / MapCoordinates.UnitsPerCell, last.Y);
        Assert.Equal(new(ArrivalEstimateStatus.Known, days), new MilitaryArrivalForecast(snapshot, rules).Estimate(unit.Id));
    }

    [Fact]
    public void SiegeEstimateSharesWaypointBudgetAndDistinguishesWeaponsWithEqualSpeedAndFootprint()
    {
        var (world, rules) = Fixture(true, unitSize: 14);
        world.RemoveUnit(9);
        var unit = world.Units[0] with { Waypoint = new(23, 50), DepartureDaysRemaining = 2 };
        world.Replace(unit);
        var snapshot = world.CapturePresentation();
        var routes = new MilitaryRouteQueryContext(snapshot, rules);
        using var diagnostics = new PathSearchDiagnostics();
        // 13 steps to the waypoint, 37 to the first shot. Round once at six steps per day.
        Assert.Equal(9, routes.Estimate(unit, unit.Id).Days);
        Assert.Equal(10, routes.Estimate(unit with { FormationId = 3 }, unit.Id).Days);
        var wide = unit with { FormationId = 1, Policies = new(true, true, true, true) };
        Assert.Equal(9, routes.Estimate(wide, unit.Id).Days);
        Assert.Equal(new WorldPosition(72, 52), routes.Plan(wide, unit.Id).Steps[^1]);
        Assert.Equal(9, routes.Estimate(unit, unit.Id).Days);
        Assert.Equal(2, diagnostics.Queries);
        Assert.Equal(new(ArrivalEstimateStatus.Known, 11), new MilitaryArrivalForecast(snapshot, rules).Estimate(unit.Id));
        // The route stays the same, but a weakened target requires a closer approach.
        void AssertArrival(uint soldiers, int durability, int travelDays)
        {
            var target = snapshot.Settlements[0] with { Soldiers = soldiers, Durability = durability };
            var next = snapshot with { Settlements = [target, snapshot.Settlements[1]] };
            routes = new MilitaryRouteQueryContext(next, rules, routes);
            Assert.Equal(travelDays, routes.Estimate(unit, unit.Id).Days);
            Assert.Equal(0, routes.Searches);
        }
        AssertArrival(1000, 20, 9);
        AssertArrival(1000, 19, 10);
        AssertArrival(999, 20, 10);
        AssertArrival(1000, 20, 9);
    }

    [Theory]
    [InlineData(25, 0, 6)]
    [InlineData(25, 3, 3)]
    [InlineData(25, 4, 0)]
    [InlineData(1, 0, 0)]
    public void SharedSiegeSlidesOnlyForDeepOverlapWithRoomAlongTheWall(int wallLength, int offset, int steps)
    {
        var (world, rules) = Fixture(true, unitSize: 6, wallLength: wallLength);
        var unit = world.Units[0] with { FormationId = 1, Position = new(67, 50) };
        world.Replace(unit);
        world.Replace(unit with { Id = 9, Position = new(67, 50 + offset) });
        var wall = rules.SettlementArea(world.Settlements[2]);
        var step = Advance(world, rules);
        Assert.True(step.Arrived);
        Assert.Equal(steps, step.Steps.Length);
        Assert.All(step.Steps, p =>
        {
            var area = rules.Travel(unit).AreaAt(p);
            Assert.False(area.Overlaps(wall));
            Assert.True(area.IntersectsExpanded(wall, 1));
        });
        Assert.Empty(Advance(world, rules).Steps);
    }

    [Fact]
    public void SharedContactCannotSlideThroughAHardObstacleOrLeaveTheTarget()
    {
        var map = new BattlefieldMap(20, 20, new int[400], [new(0, 10, null)]);
        var start = new WorldPosition(87, 47);
        var target = new MapOccupancy(new(82, 47), new(5, 25));
        var ally = new MapOccupancy(start, new(5, 5))
            { Hard = false, Avoidance = NavigationAvoidance.Friendly, SharesDestination = true };
        var blocker = new MapOccupancy(new(87, 44), new(1, 1));
        var step = map.Navigate(start, target, NavigationArrival.Range, new(4, 4), TravelMode.Land,
            [target, ally, blocker], 50, continueApproach: true);
        Assert.Equal(new WorldPosition(87, 52), step.Position);
        Assert.All(step.Steps, p => Assert.True(p.Y > start.Y));
    }

    [Fact]
    public void PursuersShareContactWithinBudgetAndResumeChasingWhenTheTargetMoves()
    {
        var (world, rules) = Pursuit(new(64, 50), size: 6);
        world.Replace(world.Units[0] with { Id = 9 });
        var first = Advance(world, rules, 35);
        Assert.Equal(30, first.Spent);
        Assert.Equal(5, first.Remainder);
        Assert.Equal(3, Math.Abs(first.Position.Y - 50));
        var next = Advance(world, rules);
        Assert.Equal(3, next.Steps.Length);
        Assert.False(MilitaryCombat.Area(world.Units[0], rules).Overlaps(MilitaryCombat.Area(world.Units[9], rules)));
        world.Replace(world.Units[1] with { Position = new(73, 50) });
        Assert.True(Advance(world, rules).Position.X > next.Position.X);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PursuitStopsBeforeEnteringTheTargetAndResumesWhenItMoves(bool engage)
    {
        var (world, rules) = Pursuit(new(63, 50), engage: engage);
        var first = Advance(world, rules);
        Assert.True(first.Arrived);
        Assert.Equal(new WorldPosition(65, 50), first.Position);
        Assert.Equal(20, first.Spent);
        Assert.Equal(engage, first.Collision is not null);
        Assert.Empty(Advance(world, rules).Steps);

        world.Replace(world.Units[1] with { Position = new(72, 50) });
        Assert.Equal(new WorldPosition(67, 50), Advance(world, rules).Position);
    }

    [Theory]
    [InlineData(66, 50, 60, 0)]  // Already aligned
    [InlineData(66, 46, 60, 40)] // Slide along the edge
    [InlineData(67, 50, 10, 10)] // Back out one step before the budget runs out
    public void OneStepOfExistingOverlapIsStable(int x, int y, int budget, int spent)
    {
        var (world, rules) = Pursuit(new(x, y));
        var step = Advance(world, rules, budget);
        Assert.Equal(new WorldPosition(66, 50), step.Position);
        Assert.All(step.Steps, p => Assert.Equal(66, p.X));
        Assert.Equal(spent, step.Spent);
        Assert.Null(step.Collision);
        var next = Advance(world, rules);
        Assert.True(next.Arrived);
        Assert.Empty(next.Steps);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeepOverlapClearsOverMultipleDaysAtCombatSpeed(bool engage)
    {
        var (world, rules) = Pursuit(new(70, 50), engage: engage);
        world.Replace(world.Units[0] with { ActiveEngagement = true });
        var target = MilitaryCombat.Area(world.Units[1], rules);
        var first = Advance(world, rules);
        Assert.False(first.Arrived);
        Assert.Equal(30, first.Spent);
        Assert.Equal(3, first.Steps.Length);
        Assert.True(MilitaryCombat.Area(world.Units[0], rules).Overlaps(target));

        var second = Advance(world, rules);
        Assert.True(second.Arrived);
        Assert.Equal(20, second.Spent);
        var area = MilitaryCombat.Area(world.Units[0], rules);
        Assert.False(area.Overlaps(target));
        Assert.True(area.IntersectsExpanded(target, 1));
    }

    [Theory]
    [InlineData(1, NavigationStatus.Arrived, 1)]
    [InlineData(100, NavigationStatus.Waiting, 0)]
    public void CoincidentCentersSeparateOnlyWhenSpaceAllows(int size, NavigationStatus status, int steps)
    {
        var (world, rules) = Pursuit(new(70, 50), size);
        var step = Advance(world, rules);
        Assert.Equal(status, step.Status);
        Assert.Equal(steps, step.Steps.Length);
        Assert.Equal(steps * 10, step.Spent);
    }

    [Fact]
    public void IgnoredEnemyOnTheRouteRemainsPassable()
    {
        var (world, rules) = Pursuit(new(48, 50), size: 1);
        world.Replace(world.Units[9] with { OwnerId = 2, CorpsId = 2 });
        var step = Advance(world, rules);
        Assert.Null(step.Collision);
        Assert.True(step.Position.X > world.Units[9].Position.X);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FriendlyWallIsSoftAndCannotPermanentlyBlockAnAttack(bool settlement)
    {
        var (world, rules) = Fixture(settlement);
        for (int day = 0; day < 12; day++) Advance(world, rules);
        Assert.True(world.Units[0].Position.X > 50);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HostileWallIsHardWithEngagementPolicyAndRemovalResumesMovement(bool settlement)
    {
        var (world, rules) = Fixture(settlement);
        world.Replace(world.Units[0] with { Policies = new(AttackApproachingEnemies: true) });
        world.Replace(world.Units[9] with { OwnerId = 2, CorpsId = 2 });
        var blocked = Advance(world, rules);
        for (int day = 1; day < 20 && blocked.Status != NavigationStatus.Waiting; day++)
            blocked = Advance(world, rules);
        Assert.Equal(NavigationStatus.Waiting, blocked.Status);
        Assert.Equal(world.Units[9].Position, blocked.Collision?.Position);

        // Recovery may move along the wall, but no step may cross it.
        using var diagnostics = new PathSearchDiagnostics();
        int wallX = world.Units[9].Position.X;
        for (int day = 0; day < 2; day++)
        {
            var step = Advance(world, rules);
            Assert.Equal(world.Units[9].Position, step.Collision?.Position);
            Assert.Equal(wallX - 1, step.Position.X);
            Assert.All(step.Steps, p => Assert.True(p.X < wallX));
        }
        Assert.True(diagnostics.Queries > 0);
        world.RemoveUnit(9);
        var resumed = Advance(world, rules);
        Assert.Equal(NavigationStatus.Moving, resumed.Status);
        Assert.True(resumed.Position.X > wallX);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CatapultStopsAtFirstShotEvenUnderReturnFireAndResumesWhenNeeded(bool settlement)
    {
        var (world, rules) = Fixture(settlement, replyRange: 10);
        world.Replace(world.Units[0] with { Position = new(57, 50) });
        var first = Advance(world, rules);
        Assert.True(first.Arrived);
        Assert.Equal(60, first.Position.X);
        Assert.True(MilitaryCombat.CanReply(world, new(settlement ? 2 : 1, settlement), new(0, false), rules));
        Assert.Empty(Advance(world, rules).Steps);

        if (settlement) world.Replace(world.Settlements[2] with { Durability = 19 });
        else world.Replace(world.Units[1] with { Position = new(74, 50) });
        Assert.True(Advance(world, rules).Position.X > first.Position.X);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SiegeThresholdReevaluatesTheCurrentApproach(bool durability)
    {
        var (world, rules) = Fixture(true);
        var unit = world.Units[0];
        var p = new WorldPosition(60, 50);
        Assert.Equal(10, MilitaryCombat.ApproachRange(world, unit, unit.Order!, rules, p));
        world.Replace(durability ? world.Settlements[2] with { Durability = 19 } : world.Settlements[2] with { Soldiers = 999 });
        Assert.Equal(1, MilitaryCombat.ApproachRange(world, unit, unit.Order!, rules, p));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OrdinaryFormationKeepsApproachingFromUnansweredHighGroundAttack(bool settlement)
    {
        var (world, rules) = Fixture(settlement);
        var unit = world.Units[0] with { FormationId = 3, Position = new(60, 50), Policies = new(AttackApproachingEnemies: true) };
        world.Replace(unit);
        var target = MilitaryCombat.TargetArea(world, unit.Order!, rules);
        Assert.True(MilitaryCombat.Area(unit, rules).IntersectsExpanded(target, MilitaryCombat.UnitRange(world, unit, unit.Order!, rules)));
        Assert.False(target.IntersectsExpanded(MilitaryCombat.Area(unit, rules), 1));
        Assert.True(Advance(world, rules).Position.X > unit.Position.X);
        NavigationStep step = Advance(world, rules);
        for (int day = 0; day < 20 && !step.Arrived; day++) step = Advance(world, rules);
        Assert.True(step.Arrived);
        var area = MilitaryCombat.Area(world.Units[0], rules);
        Assert.False(area.Overlaps(target));
        Assert.True(area.IntersectsExpanded(target, 1));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public void CoarsePreviewShowsIntentWhileExecutionUsesCombatApproach(bool catapult, bool weakened, bool relay)
    {
        var (world, rules) = Fixture(true);
        world.Replace(world.Units[0] with { FormationId = catapult ? 0 : 3, Waypoint = relay ? new(22, 72) : null });
        if (weakened) world.Replace(world.Settlements[2] with { Durability = 19 });
        var snapshot = world.CapturePresentation();
        var hash = snapshot;
        var plan = MilitaryRouteQuery.Plan(snapshot, rules, world.Units[0], 0);
        Assert.Equal(NavigationStatus.Arrived, plan.Status);
        StateAssert.Equal(hash, snapshot);
        NavigationStep step;
        int days = 0;
        do
        {
            step = Advance(world, rules);
            Assert.True(++days < 100);
        } while (!step.Arrived);
        Assert.Equal(MapCoordinates.Cell(snapshot.Units.Single(u => u.Id == 0).Position), MapCoordinates.Cell(plan.Steps[0]));
        Assert.Equal(MapCoordinates.Cell(rules.SettlementArea(world.Settlements[2]).Position), MapCoordinates.Cell(plan.Steps[^1]));
        Assert.All(plan.Steps.Zip(plan.Steps.Skip(1)), pair =>
            Assert.Equal(5, Math.Abs(pair.First.X - pair.Second.X) + Math.Abs(pair.First.Y - pair.Second.Y)));
        if (relay) Assert.Contains(new WorldPosition(22, 72), plan.Steps);
        var area = MilitaryCombat.Area(world.Units[0], rules);
        var target = rules.SettlementArea(world.Settlements[2]);
        Assert.False(area.Overlaps(target));
        Assert.Equal(!catapult || weakened, area.IntersectsExpanded(target, 1));
    }

    [Fact]
    public void CoarsePreviewSeparatesSearchLimitsFromDynamicCollision()
    {
        var (world, rules) = Fixture(true);
        var unit = world.Units[0] with { Policies = new(AttackApproachingEnemies: true) };
        world.Replace(unit);
        Assert.Equal(NavigationStatus.Planning, MilitaryRouteQuery.Plan(world.CapturePresentation(), rules, unit, 0, maximumExpanded: 1).Status);
        world.Replace(world.Units[9] with { OwnerId = 2, CorpsId = 2 });
        Assert.Equal(NavigationStatus.Arrived, MilitaryRouteQuery.Plan(world.CapturePresentation(), rules, unit, 0).Status);
        world.RemoveUnit(9);
        Assert.Equal(NavigationStatus.Arrived, MilitaryRouteQuery.Plan(world.CapturePresentation(), rules, unit, 0).Status);
    }
}
