using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Core.Tests;

public sealed class UnitPolicyAwarenessTests
{
    [Theory]
    [InlineData(0, -3, 0)] [InlineData(1, -3, 0)] [InlineData(1, -2, 1)]
    [InlineData(1, -1, 2)] [InlineData(2, -1, 3)] [InlineData(3, 0, 4)]
    [InlineData(2, 1, 5)] [InlineData(1, 1, 6)] [InlineData(1, 2, 7)]
    [InlineData(0, 3, 8)] [InlineData(-1, 3, 8)] [InlineData(-1, 2, 9)]
    [InlineData(-1, 1, 10)] [InlineData(-2, 1, 11)] [InlineData(-3, 0, 12)]
    [InlineData(-3, -1, 12)] [InlineData(-2, -1, 13)] [InlineData(-1, -1, 14)]
    [InlineData(-1, -2, 15)] [InlineData(0, 0, 0)]
    public void AwarenessBearingPreservesMapSectorBoundaries(int dx, int dy, int expected) =>
        Assert.Equal(expected, FormationVisionGeometry.Bearing(dx, dy));

    [Fact]
    public void VisionUsesDiscreteCenterDistanceAndFacingRatherThanFootprintDistance()
    {
        var origin = new WorldPosition(50, 50);
        var cone = new FormationVision(10, 90);
        Assert.True(FormationVisionGeometry.Contains(origin, WorldDirection.East, new(60, 54), cone, 0));
        Assert.False(FormationVisionGeometry.Contains(origin, WorldDirection.East, new(61, 50), cone, 0));
        Assert.True(FormationVisionGeometry.Contains(origin, WorldDirection.East, new(53, 47), cone, 0));
        Assert.False(FormationVisionGeometry.Contains(origin, WorldDirection.East, new(51, 47), cone, 0));
        Assert.False(FormationVisionGeometry.Contains(origin, WorldDirection.West, new(60, 50), cone, 0));
    }

    [Fact]
    public void ApproachChoosesCombatPowerAndRetainsAuthoredOrderAtEqualPower()
    {
        var source = Unit(1, 1, new(50, 50), 11);
        var first = Unit(30, 2, new(65, 50), 33);
        var second = Unit(2, 2, new(55, 50), 22);
        var state = World([source, first, second]).BeginMutation();
        MilitaryPolicies.ApproachDay(state, Rules(), []);
        Assert.Equal(30, state.Units[1].EngagementTargetId);
        state = World([source, first with { Soldiers = 9000 }, second]).BeginMutation();
        MilitaryPolicies.ApproachDay(state, Rules(), []);
        Assert.Equal(30, state.Units[1].EngagementTargetId);
    }

    [Fact]
    public void RulerPenaltyAffectsCandidateRankingRatherThanTheAttackDecisionStrength()
    {
        var source = Unit(1, 1, new(50, 50), 11);
        var ruler = Unit(2, 2, new(55, 50), 22);
        var other = Unit(30, 2, new(65, 50), 33);
        var snapshot = World([source, ruler, other]).CreateSnapshot();
        snapshot = snapshot with
        {
            Simulation = snapshot.Simulation with { Boundary = SimulationBoundary.Stable },
            Forces = snapshot.Forces.Select(f => f.Id == 2 ? f with { LeaderId = 22 } : f).ToArray(),
            Corps = snapshot.Corps.Select(c => c.Id == 2 ? c with { LeaderId = 22 } : c).ToArray(),
            Officers = snapshot.Officers.Select(o => o.Id == 22
                ? o with { Status = OfficerStatus.Ruler } : o).ToArray()
        };
        var state = WorldState.Restore(snapshot).BeginMutation();
        MilitaryPolicies.ApproachDay(state, Rules(), []);
        Assert.Equal(30, state.Units[1].EngagementTargetId);
    }

    [Fact]
    public void ApproachCanReplaceAnInterceptionThatLeftVisionAndCanSeeDelayedMilitaryTargets()
    {
        var source = Unit(1, 1, new(50, 50), 11) with { EngagementTargetId = 2, DepartureDaysRemaining = 3 };
        var old = Unit(2, 2, new(95, 50), 22);
        var replacement = Unit(30, 2, new(65, 50), 33) with { DepartureDaysRemaining = 4 };
        var state = World([source, old, replacement]).BeginMutation();
        MilitaryPolicies.ApproachDay(state, Rules(), []);
        Assert.Equal(30, state.Units[1].EngagementTargetId);
        Assert.Equal(source.Order, state.Units[1].Order);
    }

    [Fact]
    public void NonresponsiveStateStillMaintainsTheEncounterMemory()
    {
        var source = Unit(1, 1, new(50, 50), 11) with { Condition = UnitCondition.Confused };
        var target = Unit(2, 2, new(55, 50), 22);
        var state = World([source, target]).BeginMutation();
        MilitaryPolicies.ApproachDay(state, Rules(), []);
        Assert.False(state.Units[1].ApproachNotificationPending);
        Assert.Null(state.Units[1].EngagementTargetId);
        state.Replace(state.Units[2] with { Position = new(95, 50) });
        MilitaryPolicies.ApproachDay(state, Rules(), []);
        Assert.True(state.Units[1].ApproachNotificationPending);
    }

    [Fact]
    public void AVisiblePrimaryGarrisonPreventsInterceptionOfAnotherEnemy()
    {
        var source = Unit(1, 1, new(75, 5), 11) with
            { Order = new(MilitaryOrderKind.AttackSettlement, null, 2) };
        var other = Unit(2, 2, new(75, 15), 22);
        var state = World([source, other]).BeginMutation();
        MilitaryPolicies.ApproachDay(state, Rules(garrisons: true), []);
        Assert.False(state.Units[1].ApproachNotificationPending);
        Assert.Null(state.Units[1].EngagementTargetId);
    }

    [Fact]
    public void AwarenessSizeBonusIsAuthoredSeparatelyFromThePhysicalFootprint()
    {
        var source = Unit(1, 1, new(50, 50), 11);
        var target = Unit(2, 2, new(55, 50), 22);
        var state = World([source, target]).BeginMutation();
        Assert.Empty(UnitPolicyQueries.VisibleForeignCombatants(state, source, Rules(2)));
        Assert.Contains(new BattleSource(2, false), UnitPolicyQueries.VisibleForeignCombatants(state, source,
            Rules(2, [new(1, 3)])));
    }

    [Fact]
    public void NeutralLocationsDoNotCountAsAnEnemyInThePursuitNeighborhood()
    {
        var source = Unit(1, 1, new(50, 50), 11);
        var state = World([source]).BeginMutation();
        state.Replace(state.Settlements[2] with { OwnerId = null, CorpsId = null });
        var rules = Rules(garrisons: true);
        state.Replace(source with { Position = rules.Places[2].Position });
        Assert.Empty(UnitPolicyQueries.NearbyEnemies(state, state.Units[1], rules, 10));
    }

    [Theory]
    [InlineData(0, true, UnitPolicyResponse.PostActionAttackOrdered, 3)]
    [InlineData(1, true, UnitPolicyResponse.PostActionAttackOrdered, 3)]
    [InlineData(0, false, UnitPolicyResponse.PostActionAttackDespiteOrders, 3)]
    [InlineData(1, false, UnitPolicyResponse.PostActionReturnOrdered, null)]
    public void DecliningPrimaryPursuitAppliesPostActionOnceToAnotherEnemy(int personality, bool attack,
        UnitPolicyResponse expected, int? nextTarget)
    {
        var source = Unit(1, 1, new(50, 50), 11) with
        {
            Order = new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = 2 },
            Policies = new(AttackAfterAction: attack), ContactTarget = new(2, false)
        };
        var target = Unit(2, 2, new(51, 50), 22) with
        {
            Order = new(MilitaryOrderKind.Return, null, 2), AutonomousReturn = true, PursuitResponsePending = false
        };
        var other = Unit(3, 2, new(50, 55), 33);
        var state = World([source, target, other], personality).BeginMutation();
        List<DomainEvent> events = [];
        MilitaryPolicies.ResolvePursuit(state, Rules(), events);
        Assert.Empty(events);
        Assert.Equal(source.Order, state.Units[1].Order);
        state.Replace(target with { PursuitResponsePending = true });
        MilitaryPolicies.ResolvePursuit(state, Rules(), events);
        MilitaryOrders.ResolveOrders(state, Rules(), events);
        var result = state.Units[1];
        Assert.Equal(expected, Assert.Single(events.OfType<UnitPolicyRespondedEvent>()).Response);
        Assert.Equal(source.Order, Assert.Single(events.OfType<UnitOrderChangedEvent>()).PreviousOrder);
        Assert.Equal(nextTarget is null ? MilitaryOrderKind.Return : MilitaryOrderKind.AttackUnit, result.Order!.Kind);
        Assert.Equal(nextTarget, result.EffectiveOrder!.UnitId);
        Assert.Null(result.ContactTarget);
        Assert.False(result.AwaitingPostAction);
    }

    [Theory]
    [InlineData(true, true, 8, true, true)]
    [InlineData(true, false, 8, true, false)]
    [InlineData(false, true, 8, false, false)]
    [InlineData(false, false, 8, false, false)]
    [InlineData(true, false, 12, false, false)]
    [InlineData(true, true, 12, false, true)]
    public void RangedFireAtARetreatingEnemyDoesNotImplyPursuit(bool approach, bool pursue, int distance,
        bool fires, bool chases)
    {
        var source = Unit(1, 1, new(50, 50), 11) with
        {
            Policies = new(AttackApproachingEnemies: approach, Pursue: pursue), Waypoint = new(50, 80)
        };
        var enemy = Unit(2, 2, new(50 + distance, 50), 22) with
        {
            Order = new(MilitaryOrderKind.Return, null, 2), AutonomousReturn = true
        };
        var world = World([source, enemy]).BeginMutation();
        var rules = Rules(range: 10);
        List<DomainEvent> events = [];
        MilitaryPolicies.ApproachDay(world, rules, events);
        Assert.Equal(chases ? 2 : (int?)null, world.Units[1].EngagementTargetId);
        MilitaryCombat.AdvanceDay(world, new() { Military = rules }, events);
        Assert.Equal(fires, events.OfType<BattleDamageEvent>().Any(e => e.AttackerId == 1 && e.TargetUnitId == 2));
        MilitaryOrders.ResolveOrders(world, rules, events);
        Assert.Equal(source.Order, world.Units[1].Order);
        Assert.Equal(chases ? null : source.Waypoint, world.Units[1].ActiveWaypoint);
        if (!chases)
        {
            Assert.Null(world.Units[1].ContactTarget);
            MilitaryMovement.AdvanceDay(world, rules, events);
            Assert.True(world.Units[1].Position.Y > source.Position.Y);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABlockingRetreatingEnemyOutsideVisionIsFoughtWithoutRepeatedEntryReports(bool pursue)
    {
        var source = Unit(1, 1, new(52, 52), 11) with
        {
            Order = new(MilitaryOrderKind.Return, null, 1), Policies = new(AttackApproachingEnemies: true, Pursue: pursue)
        };
        var enemy = Unit(2, 2, new(46, 52), 22) with { Morale = 20 };
        var snapshot = World([source, enemy]).CreateSnapshot();
        snapshot = snapshot with { Simulation = snapshot.Simulation with
            { Boundary = SimulationBoundary.Stable, ActiveControl = snapshot.Simulation.Controls.Length } };
        var formation = Rules().Formations[1] with
        {
            MovementBudget = 60, Footprint = new(5, 5), Attack = new(10, true), Vision = new(0, 0)
        };
        var rules = new MilitaryRulebook(new(20, 20,
            Enumerable.Range(0, 400).Select(i => i / 20 == 10 ? 0 : 1).ToImmutableArray(),
            [new(0, 10, null), new(1, null, null)], [formation],
            [new(1, new(4, 52), new(1, 1)), new(2, new(95, 52), new(1, 1))]));
        var engine = new SimulationEngine(WorldState.Restore(snapshot), EconomyRulebook.Empty,
            PersonnelRulebook.Empty, TreasureRulebook.Empty, military: rules);
        List<DomainEvent> events = [];
        for (int day = 0; day < 4; day++)
        {
            var result = engine.AdvanceDay();
            events.AddRange(result.Events);
            Assert.Equal(source.Order, result.Snapshot.Units.Single(u => u.Id == 1).EffectiveOrder);
        }
        Assert.Single(events.OfType<BattleContactStartedEvent>(), e => e.Participant.Id == 1);
        Assert.Contains(events.OfType<BattleDamageEvent>(), e => e.AttackerId == 1 && e.TargetUnitId == 2);
        Assert.Empty(events.OfType<UnitEngagementChangedEvent>());
    }

    private static UnitState Unit(int id, int owner, WorldPosition position, int commander) =>
        new(id, owner, position, 5000)
        {
            FormationId = 1, CommanderId = commander, ServicePlaceId = owner, Morale = 80,
            Policies = new(AttackApproachingEnemies: true), Order = new(MilitaryOrderKind.Move, new(95, 95), null),
            MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(commander, BattleRank.Front))
        };

    private static MilitaryRulebook Rules(int radius = 30, ImmutableArray<SoldierVisionBonus> size = default,
        bool garrisons = false, int range = 1) =>
        new(new MilitaryDefinition(20, 20, Enumerable.Repeat(0, 400).ToImmutableArray(), [new(0, 1, null)],
            [new(1, 5, 0, 100000, 1, new(1, 1), TravelMode.Land)
            {
                Vision = new(radius, 360), Combat = new(10, 10, 10, 10, 50), Attack = new(range, true),
                Positions = San9.Tests.FormationTestData.Layout([BattleRank.Front])
            }], [new(1, new(5, 5), new(1, 1)) { Combat = garrisons ? new(10, 10, 10, 10, 50) : null },
                new(2, new(95, 5), new(1, 1)) { Combat = garrisons ? new(10, 10, 10, 10, 50) : null }])
        { PolicyRadius = 10, VisionSizeBands = size.IsDefault ? [] : size });

    private static WorldState World(IReadOnlyList<UnitState> units, int personality = 1) =>
        WorldState.Create(new(190, 1, 1), 42, [new(1, 100), new(2, 100)],
            [new(1, 1, 5000, 100, 100, 80, 500, 0, 100, 0, 100), new(2, 2, 5000, 100, 100, 80, 500, 0, 100, 0, 100)],
            units.Select(u => new OfficerState(u.CommanderId!.Value, u.OwnerId, null, new(80, 80, 80, 80), false)
                { UnitId = u.Id, Personality = u.OwnerId == 1 ? personality : 3 }), units,
            controls: [new("player", 1, ControllerKind.Player)],
            corps: [new(1, 1, null, new(10000, 10000)) { IsRoot = true }, new(2, 2, null, new(10000, 10000)) { IsRoot = true }]);
}
