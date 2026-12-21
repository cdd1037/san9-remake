using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Core.Tests;

public sealed class WaterCombatContactTests
{
    private static readonly OrdinaryAttack Melee = new(5, false) { RequiresWaterContact = true };
    private static MapOccupancy Area(int x, int y = 7, int width = 1, int height = 1) => new(new(x, y), new(width, height));
    private static MilitaryRulebook MapRules(int width, int height, Func<int, int, bool> water, IEnumerable<MapCell>? blocked = null) =>
        new(new(width, height, Enumerable.Range(0, width * height).Select(i => water(i % width, i / width) ? 1 : 0).ToImmutableArray(),
            [new(0, 1, null), new(1, null, 1) { IsWater = true }], [], [])
            { BlockedCells = (blocked ?? []).ToImmutableArray() });

    [Fact]
    public void ShorelineBuildingsAllowWaterMeleeWithoutHarborIdentity()
    {
        var rules = MapRules(8, 3, (x, _) => x < 3);
        var shore = Area(17, width: 5, height: 5);
        var inland = Area(32, width: 5, height: 5);
        Assert.True(rules.CanAttackTarget(Melee, shore, true));
        Assert.Equal(5, rules.AttackRange(Melee, Area(12), shore, true));
        Assert.False(rules.CanAttackTarget(Melee, inland, true));
        Assert.Equal(0, rules.AttackRange(Melee, Area(12), inland, true));
        Assert.Equal(20, rules.AttackRange(new(20, false), Area(12), inland, true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NearbyWaterCannotBridgeLandOrBlockedWater(bool blocked)
    {
        var rules = MapRules(5, 3, (x, _) => blocked || x != 1,
            blocked ? Enumerable.Range(0, 3).Select(y => new MapCell(1, y)) : null);
        var target = Area(17, width: 5, height: 5);
        Assert.True(rules.CanAttackTarget(Melee, target, true));
        Assert.Equal(0, rules.AttackRange(Melee with { Range = 20 }, Area(2), target, true));
    }

    [Fact]
    public void DiagonalContactCannotCutLandCornersOrReachAnInlandUnit()
    {
        var rules = MapRules(3, 3, (x, y) => x == y);
        Assert.Equal(0, rules.AttackRange(Melee, Area(4, 4), Area(7), false));
        Assert.False(rules.CanAttackTarget(Melee, Area(7, 2), false));
    }

    [Fact]
    public void ReplacementGeometryRecomputesShorelineAfterTheOldGeometryWasCached()
    {
        var rules = MapRules(8, 3, (x, _) => x < 3);
        var narrow = Area(18, width: 3, height: 3);
        var wider = Area(18, width: 7, height: 3);
        Assert.False(rules.CanAttackTarget(Melee, narrow, true));
        Assert.True(rules.CanAttackTarget(Melee, wider, true));
        Assert.Equal(5, rules.AttackRange(Melee, Area(12), wider, true));
        Assert.False(rules.CanAttackTarget(Melee, narrow, true));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(14, 0)]
    [InlineData(0, 14)]
    [InlineData(14, 14)]
    public void BuildingsAtMapEdgesIgnoreOffMapContactPoints(int x, int y)
    {
        var rules = MapRules(3, 3, (_, _) => true);
        Assert.True(rules.CanAttackTarget(Melee, Area(x, y, 5, 5), true));
    }

    private static (WorldState World, MilitaryRulebook Rules) Scenario(bool blocker = false, int blockerX = 17, int shore = 5, int targetX = 27)
    {
        var combat = new CombatProfile(100, 1000, 100, 10, 50);
        var rules = new MilitaryRulebook(new(10, 3, Enumerable.Range(0, 30).Select(i => i % 10 < shore ? 1 : 0).ToImmutableArray(),
            [new(0, 1, null), new(1, null, 1) { IsWater = true }],
            [new(100, 100, 0, 100000, 1, new(1, 1), TravelMode.Land)
                { Combat = combat, Attack = new(10, true), Positions = San9.Tests.FormationTestData.Layout([BattleRank.Front]) },
             new(200, 100, 0, 100000, 1, new(1, 1), TravelMode.Water)
                { Combat = combat, Attack = Melee, Positions = San9.Tests.FormationTestData.Layout([BattleRank.Front]) },
             new(201, 100, 0, 100000, 1, new(1, 1), TravelMode.Water)
                { Combat = combat, Attack = new(10, true), Positions = San9.Tests.FormationTestData.Layout([BattleRank.Front]) }],
            [new(1, new(2, 7), new(1, 1)) { FacilityTypeId = 8000, Combat = combat },
                new(2, new(targetX, 7), new(5, 5)) { FacilityTypeId = 8000, Combat = combat },
                new(3, new(blockerX, 7), new(5, 15)) { FacilityTypeId = 8000, Combat = combat, DestroyedAtZeroDurability = true }])
            { Facilities = [new(8000, 0, 100, new(5, 5), 0, false, true, true, 100000, null, null, null, [])] });
        var world = WorldState.Create(new(190, 1, 1), 42,
            [new(1, 100) { LeaderId = 11 }, new(2, 100) { LeaderId = 22 }],
            [new(1, 1, 10000, 100, 100, 100, 0, 0, 100, 0, 100), new(2, 2, 10000, 100, 100, 100, 0, 0, 100, 0, 100),
                new(3, blocker ? 2 : null, blocker ? 10000u : 0, blocker ? 100 : 0, 100, 100, 0, 0, 100, 0, 100) { IsDestroyed = !blocker }],
            [new(11, 1, null, new(80, 80, 80, 80), false) { UnitId = 0 },
                new(22, 2, 2, new(80, 80, 80, 80), false)],
            units: [new(0, 1, new(7, 7), 10000) { FormationId = 200, Morale = 100, ServicePlaceId = 1,
                MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(11, BattleRank.Front)) }],
            controls: [new("player", 1, ControllerKind.Player)],
            corps: [new(1, 1, 11, new(10000, 1000000)) { IsRoot = true }, new(2, 2, 22, new(10000, 1000000)) { IsRoot = true }]);
        return (world, rules);
    }

    [Fact]
    public void NavigationForecastAndCombatReachTheWaterSideOfANonHarborBuilding()
    {
        var (world, rules) = Scenario();
        var engine = new SimulationEngine(world, EconomyRulebook.Empty, PersonnelRulebook.Empty, TreasureRulebook.Empty, military: rules);
        var player = new CommandContext("player");
        var order = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, 2);
        Assert.True(engine.Execute(player, new OrderUnitCommand(Guid.NewGuid(), 1, 0, 0, order)).Submission.Accepted);
        var estimate = new MilitaryArrivalForecast(engine.Snapshot, rules).Estimate(0);
        Assert.Equal(ArrivalEstimateStatus.Known, estimate.Status);
        engine.EndControl(player);
        var events = engine.AdvanceXun().Events;
        Assert.Contains(events.OfType<BattleDamageEvent>(), e => e.AttackerId == 0 && e.SettlementId == 2 && e.SoldierLoss > 0);
        var approach = events.TakeWhile(e => e is not BattleDamageEvent).OfType<UnitMovedEvent>().ToArray();
        var position = Assert.Single(approach).To;
        Assert.True(rules.Map.IsWater(position));
        Assert.False(Area(position.X, position.Y).Overlaps(rules.BuildingArea(rules.Places[2])));
        Assert.All(approach.SelectMany(e => e.Steps), p => Assert.True(rules.Map.IsWater(p)));
        Assert.Equal(1, events.OfType<BattleDamageEvent>().First(e => e.AttackerId == 0).Clock.Day);
    }

    [Theory]
    [InlineData(5, 7, true)]
    [InlineData(5, 39, false)]
    [InlineData(4, 7, false)]
    public void AShipStopsInCaptureRangeAndDoesNotLandToTakeTheBuilding(int shore, int start, bool afloat)
    {
        var (world, rules) = Scenario(shore: shore);
        var initial = world.CreateSnapshot();
        var unit = initial.Units.Single() with { Position = new(start, 7), FormationId = 100, NavalFormationId = 201 };
        var snapshot = initial with
        {
            Units = [unit],
            Simulation = initial.Simulation with { Boundary = SimulationBoundary.Stable },
            Settlements = initial.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = 1 } : s).ToArray()
        };
        var engine = new SimulationEngine(WorldState.Restore(snapshot), EconomyRulebook.Empty,
            PersonnelRulebook.Empty, TreasureRulebook.Empty, military: rules);
        var player = new CommandContext("player");
        var order = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, 2);
        Assert.True(engine.Execute(player, new OrderUnitCommand(Guid.NewGuid(), 1, 0, 0, order)).Submission.Accepted);
        var route = new MilitaryRouteQueryContext(engine.Snapshot, rules).Estimate(engine.Snapshot.Units.Single(), 0);
        Assert.Equal(afloat, rules.Map.IsWater(MapCoordinates.Center(route.Cells[^1])));
        engine.EndControl(player);
        var result = engine.AdvanceXun();
        var position = result.Events.OfType<UnitMovedEvent>().First(e => e.UnitId == 0).To;
        Assert.Equal(afloat, rules.Map.IsWater(position));
        var body = MilitaryCombat.Area(unit, rules, position);
        var target = rules.BuildingArea(rules.Places[2]);
        Assert.True(body.IntersectsExpanded(target, MapCoordinates.UnitsPerCell));
        if (afloat) Assert.False(body.IntersectsExpanded(target, 1));
        Assert.Equal(1, result.Snapshot.Settlements.Single(s => s.Id == 2).OwnerId);
    }

    [Fact]
    public void TwoShipsShareThePathButOnlyOneCanAttackAcrossTheShore()
    {
        // Both ships can approach within one cell, but the intervening bank prevents melee.
        var (world, rules) = Scenario(targetX: 29);
        var snapshot = world.CreateSnapshot();
        var routes = new MilitaryRouteQueryContext(snapshot, rules);
        var unit = snapshot.Units.Single() with { FormationId = 100, Order = new(MilitaryOrderKind.AttackSettlement, null, 2) };
        bool Afloat(int ship)
        {
            var path = routes.Estimate(unit with { NavalFormationId = ship }, unit.Id);
            return rules.Map.IsWater(MapCoordinates.Center(path.Cells[^1]));
        }
        Assert.True(Afloat(201));
        Assert.False(Afloat(200));
        Assert.True(Afloat(201));
        Assert.Equal(1, routes.Searches);
    }

    [Fact]
    public void RouteEstimateDoesNotPredictDailyWaterContactBlocking()
    {
        var (world, rules) = Scenario(blocker: true);
        var engine = new SimulationEngine(world, EconomyRulebook.Empty, PersonnelRulebook.Empty, TreasureRulebook.Empty, military: rules);
        var order = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, 2);
        Assert.True(engine.Execute(new("player"), new OrderUnitCommand(Guid.NewGuid(), 1, 0, 0, order)).Submission.Accepted);
        Assert.Equal(ArrivalEstimateStatus.Known, new MilitaryArrivalForecast(engine.Snapshot, rules).Estimate(0).Status);
    }

    [Fact]
    public void OtherBuildingsBlockContactAndDestructionUpdatesTheSpatialIndex()
    {
        var (world, rules) = Scenario(blocker: true);
        var mutation = world.BeginMutation();
        var unit = mutation.Units[0] with { Position = new(12, 7) };
        var attack = Melee with { Range = 20 };
        IWorldQuery query = mutation;
        int Range() => rules.AttackRange(attack, MilitaryCombat.Area(unit, rules), rules.SettlementArea(mutation.Settlements[2]), true,
            p => query.BlocksWaterContact(rules, p, 2));
        Assert.Equal(0, Range());
        mutation.Replace(mutation.Settlements[3] with { IsDestroyed = true, OwnerId = null, CorpsId = null, Soldiers = 0, Durability = 0 });
        Assert.Equal(20, Range());
    }

    [Fact]
    public void SharedLayoutKeepsOwnershipAndDiplomacyLocalToEachQuery()
    {
        var (world, rules) = Scenario(blocker: true);
        var frozen = new WorldQuery(world.CreateSnapshot());
        var live = world.BeginMutation();
        var layout = rules.Buildings(frozen.Settlements);
        MapOccupancy Passage(IWorldQuery source) => source.MovementOccupancy(rules, 1, new(), null, null)
            .Single(area => area.Object == new MapObjectReference(3, true));

        Assert.True(Passage(frozen).Hard);
        Assert.True(Passage(live).Hard);
        live.SetRelation(new(1, 2, 80));
        Assert.False(Passage(live).Hard);
        live.SetRelation(new(1, 2, 0));
        live.Replace(live.Settlements[3] with { OwnerId = 1, CorpsId = 1 });
        Assert.False(Passage(live).Hard);
        Assert.Same(layout, rules.Buildings(live.Settlements));
        Assert.True(Passage(frozen).Hard);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProjectedConstructionAndRelocationLeaveFrozenContactUnchanged(bool contactBeforeChange)
    {
        var (world, rules) = Scenario();
        var frozen = new WorldQuery(world.CreateSnapshot());
        var live = world.BeginMutation();
        var first = new WorldPosition(13, 7);
        var second = new WorldPosition(18, 7);
        bool Blocked(IWorldQuery query, WorldPosition point, int? target = null) =>
            query.BlocksWaterContact(rules, point, target);

        // Both views already use the same building rectangles for ordinary movement.
        frozen.MovementOccupancy(rules, 1, new(), null, null);
        live.MovementOccupancy(rules, 1, new(), null, null);
        if (contactBeforeChange) Assert.False(Blocked(frozen, first));

        var fort = new SettlementState(4, 1, 0, 100, 100, 50, 0, 0, 100, 0, 100)
            { Kind = SettlementKind.Facility, CorpsId = 1, Facility = new(8000, first) };
        live.AddSettlement(fort);
        Assert.True(Blocked(live, first));
        Assert.False(Blocked(live, first, fort.Id));
        Assert.False(Blocked(frozen, first));

        live.Replace(fort with { Facility = new(8000, second) });
        Assert.False(Blocked(live, first));
        Assert.True(Blocked(live, second));
        Assert.False(Blocked(frozen, second));
        // The building clips the next cell. Only the covered point blocks contact.
        Assert.True(Blocked(live, new(20, 7)));
        Assert.False(Blocked(live, new(21, 7)));
        Assert.Contains(live.MovementOccupancy(rules, 1, new(), null, null),
            a => a.Object == new MapObjectReference(4, true) && a.Position == second);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ContactAndPassageQueriesShareTheCurrentRulebookGeometry(bool frozen)
    {
        var (world, original) = Scenario(blocker: true);
        var (_, moved) = Scenario(blocker: true, blockerX: 37);
        IWorldQuery query = frozen ? new WorldQuery(world.CreateSnapshot()) : world.BeginMutation();
        var point = new WorldPosition(17, 7);
        Assert.True(query.BlocksWaterContact(original, point, null));
        var before = query.MovementOccupancy(original, 1, new(), 0, null);
        Assert.False(query.BlocksWaterContact(moved, point, null));
        var after = query.MovementOccupancy(moved, 1, new(), 0, null);
        Assert.Contains(before, a => a.Object == new MapObjectReference(3, true) && a.Contains(point));
        Assert.DoesNotContain(after, a => a.Object == new MapObjectReference(3, true) && a.Contains(point));
        Assert.True(query.BlocksWaterContact(original, point, null));
    }

    [Fact]
    public void CombatExpiresPassiveContactAcrossABlockedWaterCorner()
    {
        var (world, _) = Scenario();
        var rules = new MilitaryRulebook(new(3, 3, [1, 0, 0, 0, 1, 0, 0, 0, 1],
            [new(0, 1, null), new(1, null, 1) { IsWater = true }],
            [new(200, 100, 0, 100000, 1, new(1, 1), TravelMode.Water)
                { Combat = new(10, 10, 10, 10, 50), Attack = Melee, Positions = San9.Tests.FormationTestData.Layout([BattleRank.Front]) }], []));
        var mutation = world.BeginMutation();
        mutation.Replace(mutation.Units[0] with { Position = new(4, 4), ActiveEngagement = true, ContactTarget = new(1, false) });
        var defender = mutation.Units[0] with { Id = 1, OwnerId = 2, Position = new(7, 7),
            ActiveEngagement = false, PassiveEngagement = true, ContactTarget = null, MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty) };
        mutation.AddUnit(defender);
        MilitaryEngagements.ClearExpired(mutation, rules);
        Assert.False(mutation.Units[1].PassiveEngagement);
    }
}
