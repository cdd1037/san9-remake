using San9.Tests;
using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Core.Tests;

public sealed class FacilityConstructionTests
{
    [Theory]
    [InlineData(20000u, true)]
    [InlineData(20001u, false)]
    public void ConstructionEnforcesRulerCapacityBeyondThePreparationView(uint soldiers, bool accepted)
    {
        var snapshot = Engine().Snapshot;
        var world = WorldState.Restore(snapshot with
            { Settlements = snapshot.Settlements.Select(s => s with { Soldiers = 30000 }).ToArray() });
        var engine = Engine(world);
        var before = engine.Snapshot;
        var command = Command() with { Soldiers = soldiers };
        Assert.Equal(accepted ? CommandRejection.None : CommandRejection.InvalidTask,
            engine.GetPreparationEligibility(Player, command));
        var result = engine.Execute(Player, command);
        Assert.Equal(accepted, result.Submission.Accepted);
        if (accepted) Assert.Equal(soldiers, Assert.Single(engine.Snapshot.Units).Soldiers);
        else StateAssert.Equal(before, engine.Snapshot);
    }

    private static readonly CommandContext Player = new("player");
    private static readonly PersonnelRulebook Geography = new([new(1, new(2, 2)), new(2, new(27, 2)), new(8000, new(17, 2))],
        new Dictionary<int, int> { [1] = 1, [2] = 2, [8000] = 1 });
    private static readonly MilitaryRulebook Military = CreateMilitary();
    private static MilitaryRulebook CreateMilitary(bool hostsPeople = true, bool needsTechnology = false, bool attacksWalls = false, int members = 1,
        bool allowsConstruction = true, int maxDurability = 600) => new(new(6, 1, [0, 0, 0, 0, 0, 0], [new(0, 1, null)],
        [new(1, 5, 50, 100000, members, new(1, 1), TravelMode.Land)
            { Combat = new(10, 10, 1000, 10, 50), Attack = new(1, attacksWalls), Positions = San9.Tests.FormationTestData.Layout([.. Enumerable.Repeat(BattleRank.Front, members)]) },
         new(2, 5, 50, 100000, members, new(1, 1), TravelMode.Land)
            { Combat = new(10, 10, 1000, 10, 50), Positions = San9.Tests.FormationTestData.Layout([.. Enumerable.Repeat(BattleRank.Front, members)]) }],
        [new(1, new(2, 2), new(1, 1)) { FacilityTypeId = 0 },
         new(2, new(27, 2), new(1, 1)) { FacilityTypeId = 0 }])
    {
        ConstructionFormations = new(2, null),
        Facilities = [new(0, 0, 600, new(1, 1), 15, false, true, true, 500000, null, null, null, []),
            new(9000, 1000, maxDurability, new(3, 3), 15, true, hostsPeople, hostsPeople, 250000,
                needsTechnology ? 20 : null, needsTechnology ? 19 : null, null, [])
                { Combat = new(10, 10, 0, 10, 50), DestroyedAtZeroDurability = true,
                    ConstructionGrowthTacticId = needsTechnology ? 20 : 19 }],
        Tactics = [new(19, 6, TacticEffect.Construction, 0, 0, 0, false, false, []),
            new(20, 6, TacticEffect.StoneFormation, 0, 0, 0, false, false, [])],
        ConstructionSites = allowsConstruction ? [new(8000, new(17, 2), [9000])] : []
    });
    private static SimulationEngine Engine(WorldState? world = null, MilitaryRulebook? military = null, PersonnelRulebook? geography = null) => new(world ?? WorldState.Create(new(190, 1, 1), 42,
        [new(1, 100) { LeaderId = 11 }], [new(1, 1, 20000, 600, 600, 100, 0, 0, 100, 0, 100)],
        [new(11, 1, 1, new(100, 100, 100, 100), false) { Status = OfficerStatus.Ruler }],
        controls: [new("player", 1, ControllerKind.Player)], corps: [new San9.Core.Domain.CorpsState(1, 1, 11, new(10000, 1000000)) { IsRoot = true }]), EconomyRulebook.Empty, geography ?? Geography, TreasureRulebook.Empty, military: military ?? Military);
    private static ConstructFacilityCommand Command(long sequence = 0) => new(Guid.NewGuid(), 1, sequence, 1, [11], 10000, 8000, 9000, new(17, 2));

    [Theory]
    [InlineData(2)]
    [InlineData(null)]
    public void ConstructionInForeignOrUnownedCityTerritoryContinuesAfterCityOwnershipChanges(int? cityOwner)
    {
        var geography = new PersonnelRulebook([new(1, new(2, 2)), new(2, new(27, 2)), new(8000, new(17, 2))],
            new Dictionary<int, int> { [1] = 1, [2] = 2, [8000] = 2 });
        var initial = Engine().CaptureStableState();
        var engine = Engine(WorldState.Restore(initial with
        {
            Forces = [.. initial.Forces, new(2, 100)],
            Corps = [.. initial.Corps, new(2, 2, null, new(10000, 1000000)) { IsRoot = true }],
            Simulation = initial.Simulation with { NextCorpsId = 3 },
            Settlements = [.. initial.Settlements, new(2, cityOwner, 0, 600, 600, 100, 0, 0, 100, 0, 100)
                { CorpsId = cityOwner }]
        }), geography: geography);
        var order = new MilitaryOrder(MilitaryOrderKind.Construct, null, null) { Construction = new(8000, 9000, new(17, 2)) };
        var forecast = new MilitaryArrivalForecast(engine.Snapshot, Military, geography.RegionCities, TreasureRulebook.Empty);
        Assert.Equal(ArrivalEstimateStatus.Known, forecast.EstimateDeployment(new(1, 2, null, order, new(), Soldiers: 10000)).Status);
        Assert.True(engine.Execute(Player, Command()).Submission.Accepted);
        var first = Advance(engine);
        Assert.Contains(first.Events.OfType<FacilityConstructionChangedEvent>(), e => e.Phase == "started");
        Assert.Equal(1, engine.Snapshot.Settlements.Single(s => s.Id == 8000).OwnerId);
        var saved = engine.CaptureStableState();
        int nextOwner = cityOwner == 2 ? 1 : 2;
        engine = Engine(WorldState.Restore(saved with
        {
            Settlements = saved.Settlements.Select(s => s.Id == 2 ? s with { OwnerId = nextOwner, CorpsId = nextOwner } : s).ToArray()
        }), geography: geography);
        Assert.Equal(ArrivalEstimateStatus.Known,
            new MilitaryArrivalForecast(engine.Snapshot, Military, geography.RegionCities, TreasureRulebook.Empty)
                .Estimate(Assert.Single(engine.Snapshot.Units).Id).Status);
        List<DomainEvent> events = [];
        for (int i = 0; i < 3 && engine.Snapshot.Units.Count > 0; i++) events.AddRange(Advance(engine).Events);
        Assert.DoesNotContain(events.OfType<FacilityConstructionChangedEvent>(), e => e.Phase == "cancelled");
        Assert.Single(events.OfType<FacilityConstructionChangedEvent>(), e => e.Phase == "completed");
        Assert.Equal(1, engine.Snapshot.Settlements.Single(s => s.Id == 8000).OwnerId);
        Assert.Equal(8000, engine.Snapshot.Officers.Single().SettlementId);
        Assert.Equal(9000u, engine.Snapshot.Corps.Single(c => c.Id == 1).Treasury.Money);
    }

    [Fact]
    public void CompletedConstructionRemainsAWorldFactWhenBuildingRulesChange()
    {
        var engine = Engine();
        Assert.True(engine.Execute(Player, Command()).Submission.Accepted);
        for (int i = 0; i < 5 && engine.Snapshot.Units.Count > 0; i++) Advance(engine);
        var saved = engine.CaptureStableState();
        var facility = saved.Settlements.Single(s => s.Id == 8000);
        Assert.Null(facility.Facility!.BuilderUnitId);
        Assert.True(facility.CanHostPersons);
        var revised = CreateMilitary(hostsPeople: false, allowsConstruction: false, maxDurability: 300);
        var restored = Engine(WorldState.Restore(saved), revised);
        Assert.Equal(facility, restored.Snapshot.Settlements.Single(s => s.Id == 8000));
    }

    [Fact]
    public void RemovedConstructionSiteInvalidatesTravelingOrderAtExecutionNotLoad()
    {
        var engine = Engine();
        Assert.True(engine.Execute(Player, Command()).Submission.Accepted);
        var revised = CreateMilitary(allowsConstruction: false);
        var restored = Engine(WorldState.Restore(engine.CaptureStableState()), revised);
        Assert.NotNull(Assert.Single(restored.Snapshot.Units).Order!.Construction);
        Advance(restored);
        Assert.DoesNotContain(restored.Snapshot.Units, u => u.Order?.Construction is not null);
        Assert.DoesNotContain(restored.Snapshot.Settlements, s => s.Id == 8000 && !s.IsDestroyed);
    }

    [Fact]
    public void ArrivalForecastUsesConstructionApproachAndCurrentEligibility()
    {
        var engine = Engine();
        Assert.True(engine.Execute(Player, Command()).Submission.Accepted);
        var snapshot = engine.CaptureStableState();
        // At five units per day the team reaches the near edge a day before the center.
        var builder = Assert.Single(snapshot.Units) with { Position = new(5, 2) };
        snapshot = snapshot with { Units = [builder] };
        engine = Engine(WorldState.Restore(snapshot));
        int id = builder.Id;
        var route = new MilitaryRouteQueryContext(snapshot, Military).Estimate(builder, id);
        var estimate = new MilitaryArrivalForecast(snapshot, Military, Geography.RegionCities, TreasureRulebook.Empty).Estimate(id);
        Assert.Equal(2, route.Days);
        Assert.Equal(estimate.Days, route.Days);
        Assert.Equal(ArrivalEstimateStatus.Known, estimate.Status);
        var lostCity = snapshot with { Settlements = snapshot.Settlements.Select(s => s with { Durability = 0 }).ToArray() };
        Assert.Equal(ArrivalEstimateStatus.NotApplicable,
            new MilitaryArrivalForecast(lostCity, Military, Geography.RegionCities, TreasureRulebook.Empty).Estimate(id).Status);
        var events = Advance(engine).Events;
        var arrival = events.OfType<UnitMovedEvent>().First(e => e.Status == NavigationStatus.Arrived);
        Assert.Equal(Math.Max(1L, estimate.Days!.Value), arrival.Clock.DayNumber - snapshot.Clock.DayNumber + 1);
        Assert.Equal(arrival.Clock, events.OfType<FacilityConstructionChangedEvent>().Single(e => e.Phase == "started").Clock);
    }

    [Theory]
    [InlineData(22, true)]
    [InlineData(27, false)]
    public void ConstructionDeploymentChecksTheEffectiveShoreFootprint(int startX, bool accepted)
    {
        var home = new WorldPosition(startX, 27);
        var site = new WorldPosition(27, 22);
        var military = new MilitaryRulebook(new(10, 10,
            Enumerable.Range(0, 100).Select(i => i % 10 < 5 && i / 10 >= 5 ? 1 : 0).ToImmutableArray(),
            [new(0, 10, null), new(1, null, 10) { IsWater = true }],
            [new(0, 100, 0, 100000, 1, new(4, 4), TravelMode.Land) { SoldierFootprints = [new(50000, new(10, 10))] },
             new(1, 100, 0, 100000, 1, new(4, 4), TravelMode.Water)],
            [new(1, home, new(1, 1)) { FacilityTypeId = 0 }])
        {
            ConstructionFormations = new(0, 1),
            Facilities = [new(0, 0, 600, new(1, 1), 15, false, true, true, 500000, null, null, null, []),
                new(9000, 1000, 600, new(4, 4), 15, true, true, true, 250000, null, null, null, [])],
            ConstructionSites = [new(8000, site, [9000])]
        });
        var geography = new PersonnelRulebook([new(1, home), new(8000, site)],
            new Dictionary<int, int> { [1] = 1, [8000] = 1 });
        var state = WorldState.Create(new(190, 1, 1), 42, [new(1, 100) { LeaderId = 11, RankId = 5 }],
            [new(1, 1, 100000, 600, 600, 100, 0, 0, 100, 0, 100)],
            [new(11, 1, 1, new(100, 100, 100, 100), false) { Status = OfficerStatus.Ruler }],
            controls: [new("player", 1, ControllerKind.Player)],
            corps: [new(1, 1, 11, new(10000, 1000000)) { IsRoot = true }]);
        var engine = new SimulationEngine(state, EconomyRulebook.Empty, geography, TreasureRulebook.Empty,
            governance: new([], new Dictionary<int, int> { [5] = 1 }, new Dictionary<int, uint> { [5] = 60000 }), military: military);
        var request = new DeploymentArrivalRequest(1, 0, 1,
            new(MilitaryOrderKind.Construct, null, null) { Construction = new(8000, 9000, site) }, new(), Soldiers: 50000);
        var estimate = new MilitaryArrivalForecast(state.CreateSnapshot(), military, geography.RegionCities,
            TreasureRulebook.Empty).EstimateDeployment(request);
        var result = engine.Execute(Player, new ConstructFacilityCommand(Guid.NewGuid(), 1, 0, 1, [11], 50000, 8000, 9000, site));
        Assert.Equal(accepted, result.Submission.Accepted);
        if (!accepted)
        {
            Assert.Equal(CommandRejection.NoDestination, result.Submission.Rejection);
            Assert.Equal(ArrivalEstimateStatus.NotApplicable, estimate.Status);
            Assert.Empty(engine.CaptureStableState().Units);
            return;
        }
        Assert.Equal(new(ArrivalEstimateStatus.Known, 1), estimate);
        var departureDate = engine.CaptureStableState().Clock;
        var events = Advance(engine).Events;
        var started = Assert.Single(events.OfType<FacilityConstructionChangedEvent>(), e => e.Phase == "started");
        Assert.Equal(Math.Max(1L, estimate.Days!.Value), started.Clock.DayNumber - departureDate.DayNumber + 1);
    }

    [Theory]
    [InlineData(24)]
    [InlineData(25)]
    public void ConstructionFindsClearArrivalAfterShoreFootprintExpansion(int startX)
    {
        var rules = new MilitaryRulebook(new(10, 10,
            Enumerable.Range(0, 100).Select(i => i % 10 < 5 && i / 10 >= 5 ? 1 : 0).ToImmutableArray(),
            [new(0, 10, null), new(1, null, 10) { IsWater = true }],
            [new(0, 100, 0, 100000, 1, new(4, 4), TravelMode.Land) { SoldierFootprints = [new(50000, new(10, 10))] },
             new(1, 100, 0, 100000, 1, new(4, 4), TravelMode.Water)],
            [new(1, new(2, 2), new(1, 1)) { FacilityTypeId = 0 }])
        {
            ConstructionFormations = new(0, 1),
            Facilities = [new(0, 0, 600, new(1, 1), 15, false, true, true, 500000, null, null, null, []),
                new(9000, 1000, 600, new(4, 4), 15, true, true, true, 250000, null, null, null, [])],
            ConstructionSites = [new(8000, new(27, 22), [9000])]
        });
        var geography = new PersonnelRulebook([new(1, new(2, 2)), new(8000, new(27, 22))],
            new Dictionary<int, int> { [1] = 1, [8000] = 1 });
        var simulation = new SimulationRules { Military = rules, Personnel = geography };
        var builder = new UnitState(0, 1, new(startX, 27), 50000)
        {
            CommanderId = 11, FormationId = 0, NavalFormationId = 1, Morale = 90, CorpsId = 1, ServicePlaceId = 1,
            Order = new(MilitaryOrderKind.Construct, null, null) { Construction = new(8000, 9000, new(27, 22)) }
        };
        var state = WorldState.Create(new(190, 1, 1), 0, [new(1, 100) { LeaderId = 11 }],
            [new(1, 1, 100000, 600, 600, 100, 0, 0, 100, 0, 100)],
            [new(11, 1, null, new(100, 100, 100, 100), false) { UnitId = 0, Status = OfficerStatus.Ruler }], [builder],
            corps: [new(1, 1, 11, new(10000, 1000000)) { IsRoot = true }]);
        var snapshot = state.CreateSnapshot();
        MilitaryMovement.Validate(snapshot, rules);
        var site = new MapOccupancy(new(27, 22), new(4, 4));
        Assert.Equal(startX == 25, MilitaryCombat.Area(builder, rules).Overlaps(site));
        var estimate = new MilitaryArrivalForecast(snapshot, rules, geography.RegionCities, TreasureRulebook.Empty).Estimate(0);
        var world = state.BeginMutation();
        List<DomainEvent> events = [];
        FacilityConstruction.MoveBuilders(world, simulation, events);
        Assert.Empty(events.OfType<FacilityConstructionChangedEvent>());
        FacilityConstruction.AdvanceDay(world, simulation, events);
        Assert.False(MilitaryCombat.Area(world.Units[0], rules).Overlaps(site));
        Assert.Equal(NavigationStatus.Arrived, Assert.Single(events.OfType<UnitMovedEvent>()).Status);
        var started = Assert.Single(events.OfType<FacilityConstructionChangedEvent>(), e => e.Phase == "started");
        int actualDays = checked((int)(started.Clock.DayNumber - snapshot.Clock.DayNumber + 1));
        Assert.Equal(1, actualDays);
        Assert.Equal(new(ArrivalEstimateStatus.Known, actualDays), estimate);
        Assert.True(world.Settlements.ContainsKey(8000));
        Assert.Equal(builder, snapshot.Units.Single());
    }

    [Theory]
    [InlineData("controller")]
    [InlineData("issuer")]
    [InlineData("sequence")]
    public void ConstructionRejectsUnauthorizedOrStaleEnvelopesWithoutSideEffects(string invalid)
    {
        var engine = Engine();
        var command = Command();
        Assert.True(engine.Validate(Player, command).Accepted);
        var before = engine.Snapshot;
        var result = engine.Execute(invalid == "controller" ? new("outsider") : Player,
            invalid == "issuer" ? command with { IssuerId = 2 } : invalid == "sequence" ? command with { Sequence = 1 } : command);
        Assert.False(result.Submission.Accepted);
        StateAssert.Equal(before, engine.Snapshot);
        Assert.Empty(result.Events);
    }

    [Fact]
    public void PreviouslyValidConstructionRechecksCurrentFundsAndCannotReserveATargetTwice()
    {
        var engine = Engine();
        var command = Command();
        Assert.True(engine.Validate(Player, command).Accepted);
        var initial = engine.CaptureStableState();
        var poorer = Engine(WorldState.Restore(initial with { Corps = initial.Corps.Select(f => f with { Treasury = f.Treasury with { Money = 999 } }).ToArray() }));
        var before = poorer.Snapshot;
        Assert.False(poorer.Execute(Player, command).Submission.Accepted);
        StateAssert.Equal(before, poorer.Snapshot);
        Assert.True(engine.Execute(Player, command).Submission.Accepted);
        before = engine.Snapshot;
        foreach (var duplicate in new[] { command, command with { CommandId = Guid.NewGuid(), Sequence = engine.Snapshot.Simulation.NextSequence } })
        {
            var rejected = engine.Execute(Player, duplicate);
            Assert.False(rejected.Submission.Accepted);
            Assert.Empty(rejected.Events);
            StateAssert.Equal(before, engine.Snapshot);
        }
        Assert.Single(engine.Snapshot.Units);
        Assert.Equal(9000u, engine.Snapshot.Corps.Single(c => c.IsRoot).Treasury.Money);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public void RivalForcesCanReserveTheSameRegionUntilOneStartsWork(bool firstPaused, int winner)
    {
        var engine = Engine(WorldState.Create(new(190, 1, 1), 42,
            [new(1, 100) { LeaderId = 11 }, new(2, 100) { LeaderId = 21 }],
            [new(1, 1, 20000, 600, 600, 100, 0, 0, 100, 0, 100), new(2, 2, 20000, 600, 600, 100, 0, 0, 100, 0, 100)],
            [new(11, 1, 1, new(100, 100, 100, 100), false) { Status = OfficerStatus.Ruler },
             new(21, 2, 2, new(100, 100, 100, 100), false) { Status = OfficerStatus.Ruler }],
            controls: [new("player", 1, ControllerKind.Player), new("other", 2, ControllerKind.Player)],
            corps: [new(1, 1, 11, new(10000, 1000000)) { IsRoot = true }, new(2, 2, 21, new(10000, 1000000)) { IsRoot = true }]));
        Assert.True(engine.Execute(Player, Command()).Submission.Accepted);
        var snapshot = engine.Snapshot;
        var forecast = new MilitaryArrivalForecast(snapshot, Military, Geography.RegionCities, TreasureRulebook.Empty);
        var order = Assert.Single(snapshot.Units).Order!;
        Assert.Equal(ArrivalEstimateStatus.NotApplicable, forecast.EstimateDeployment(new(1, 2, null, order, new())).Status);
        Assert.Equal(ArrivalEstimateStatus.Known, forecast.EstimateDeployment(new(2, 2, null, order, new())).Status);
        engine.EndControl(Player);
        var rival = Command(engine.Snapshot.Simulation.NextSequence) with { IssuerId = 2, SettlementId = 2, OfficerIds = [21] };
        Assert.True(engine.Execute(new("other"), rival).Submission.Accepted);
        var saved = engine.CaptureStableState();
        engine = Engine(WorldState.Restore(saved with
        {
            Units = saved.Units.Select(u => u.OwnerId == 1 ? u with
            {
                Position = new(15, 2), Condition = firstPaused ? UnitCondition.NoFormation : UnitCondition.Normal,
                ConditionDaysRemaining = firstPaused ? 10 : 0
            } : u with { Position = new(19, 2) }).ToArray()
        }));
        engine.EndControl(new("other"));
        var events = engine.AdvanceXun().Events;
        var started = Assert.Single(events.OfType<FacilityConstructionChangedEvent>(), e => e.Phase == "started");
        var aborted = Assert.Single(events.OfType<UnitPolicyRespondedEvent>(), e => e.Response == UnitPolicyResponse.ConstructionAborted);
        Assert.Equal(started.Clock, aborted.Clock);
        Assert.Equal(3 - winner, aborted.HomeId);
        Assert.Equal(winner, engine.Snapshot.Settlements.Single(s => s.Id == 8000).OwnerId);
        Assert.Equal(winner, Assert.Single(engine.Snapshot.Units).OwnerId);
        Assert.All(engine.Snapshot.Corps, c => Assert.Equal(9000u, c.Treasury.Money));
    }

    [Fact]
    public void ConfusedConstructionSourceRejectsWithoutReservingOrSpending()
    {
        var engine = Engine(); var command = Command();
        Assert.True(engine.Validate(Player, command).Accepted);
        var initial = engine.CaptureStableState();
        var confused = Engine(WorldState.Restore(initial with { Settlements = initial.Settlements
            .Select(s => s.Id == 1 ? s with { ConfusionDaysRemaining = 12 } : s).ToArray() }));
        var before = confused.Snapshot;
        Assert.Equal(CommandRejection.SettlementConfused, confused.Validate(Player, command).Rejection);
        var rejected = confused.Execute(Player, command);
        Assert.Equal(CommandRejection.SettlementConfused, rejected.Submission.Rejection);
        Assert.Empty(rejected.Events); StateAssert.Equal(before, confused.Snapshot);
        Advance(confused); Advance(confused);
        Assert.True(confused.Execute(Player, command with { Sequence = confused.Snapshot.Simulation.NextSequence }).Submission.Accepted);
        Assert.Single(confused.Snapshot.Units);
    }

    private static AdvanceXunResult Advance(SimulationEngine engine)
    {
        engine.EndControl(Player);
        return engine.AdvanceXun();
    }

    [Fact]
    public void ConstructionGrowthFollowsWorkMilestonesAndStopsAfterCompletion()
    {
        var engine = Engine();
        Assert.True(engine.Execute(Player, Command()).Submission.Accepted);
        Assert.Equal(0, engine.Snapshot.Officers.Single().TacticProficiencies[6]);
        List<DomainEvent> events = [];
        for (int i = 0; i < 4; i++) events.AddRange(Advance(engine).Events);
        var phases = events.OfType<FacilityConstructionChangedEvent>().ToArray();
        Assert.Single(phases, e => e.Phase == "started");
        Assert.Single(phases, e => e.Phase == "completed");
        int expected = 6 + phases.Count(e => e.Phase == "progress");
        Assert.Equal(expected, engine.Snapshot.Officers.Single().TacticProficiencies[6]);
        Assert.Equal(expected, events.OfType<TacticProficiencyGrownEvent>().Sum(e => e.Current - e.Previous));
        Assert.DoesNotContain(Advance(engine).Events, e => e is TacticProficiencyGrownEvent or TacticLearnedEvent);
    }

    [Fact]
    public void PausedAndCancelledConstructionDoNotGrantGrowth()
    {
        var engine = Engine();
        Assert.True(engine.Execute(Player, Command()).Submission.Accepted);
        Advance(engine);
        var saved = engine.CaptureStableState();
        var paused = Engine(WorldState.Restore(saved with { Units = saved.Units.Select(u => u with
            { Condition = UnitCondition.Confused, ConditionDaysRemaining = 100 }).ToImmutableArray() }));
        Assert.DoesNotContain(Advance(paused).Events, e => e is TacticProficiencyGrownEvent or TacticLearnedEvent or OfficerAbilityGrownEvent);
        Assert.True(engine.Execute(Player, new OrderUnitCommand(Guid.NewGuid(), 1, engine.Snapshot.Simulation.NextSequence, 0,
            new(MilitaryOrderKind.Return, null, 1))).Submission.Accepted);
        Assert.DoesNotContain(Advance(engine).Events, e => e is TacticProficiencyGrownEvent or TacticLearnedEvent or OfficerAbilityGrownEvent);
    }

    [Theory]
    [InlineData(false, 100)]
    [InlineData(true, 100)]
    [InlineData(true, 999)]
    public void ConstructionGrowthUsesCurrentMembersMasteryAndSaturation(bool mastered, int initial)
    {
        var original = Engine().CaptureStableState();
        var engine = Engine(WorldState.Restore(original with { Officers = original.Officers.Select(p => p with
        {
            TacticProficiencies = p.TacticProficiencies.SetItem(6, initial),
            MasteredCategories = mastered ? [6] : []
        }).ToImmutableArray() }));
        Assert.True(engine.Execute(Player, Command()).Submission.Accepted);
        List<DomainEvent> events = [];
        for (int i = 0; i < 4; i++) events.AddRange(Advance(engine).Events);
        int after = engine.Snapshot.Officers.Single().TacticProficiencies[6];
        int progress = events.OfType<FacilityConstructionChangedEvent>().Count(e => e.Phase == "progress");
        Assert.Equal(Math.Min(1000, initial + (6 + progress) * (mastered ? 3 : 1)), after);
    }

    [Fact]
    public void ConstructionMilestonesCanTeachTheUnselectedConstructionTactic()
    {
        var initial = Engine().CaptureStableState();
        var engine = Engine(WorldState.Restore(initial with { Officers = initial.Officers.Select(p => p with
            { TacticProficiencies = p.TacticProficiencies.SetItem(6, 1000) }).ToImmutableArray() }));
        Assert.True(engine.Execute(Player, Command()).Submission.Accepted);
        List<DomainEvent> events = [];
        for (int i = 0; i < 4; i++) events.AddRange(Advance(engine).Events);
        var learned = Assert.Single(events.OfType<TacticLearnedEvent>());
        Assert.Equal(19, learned.TacticId);
        Assert.Equal(11, learned.OfficerId);
        Assert.Contains(events.OfType<FacilityConstructionChangedEvent>(),
            e => e.Clock == learned.Clock && e.Phase is "started" or "completed");
        Assert.Contains(19, engine.Snapshot.Officers.Single().LearnedTactics);
        Assert.Null(engine.Snapshot.Officers.Single().EquippedTacticId);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ReplacementCommanderContinuesConstructionAcrossRestore(bool started, bool injured)
    {
        var military = CreateMilitary(members: 2);
        var initial = Engine().CaptureStableState();
        var engine = Engine(WorldState.Restore(initial with
        {
            Officers = [.. initial.Officers, new(12, 1, 1, new(80, 80, 80, 90), false),
                new(13, 1, 1, new(80, 80, 80, 75), false)]
        }), military);
        Assert.True(engine.Execute(Player, Command() with { OfficerIds = [12, 13] }).Submission.Accepted);
        if (started) Advance(engine);
        var state = WorldState.Restore(engine.CaptureStableState());
        var world = state.BeginMutation();
        int id = Assert.Single(world.Units.Values).Id;
        Assert.Equal(12, world.Units[id].CommanderId);
        if (started) world.Replace(world.Settlements[8000] with { Durability = 540 });
        if (injured)
        {
            world.Replace(world.Officers[12] with { Injury = 5 });
            world.MaintainLeadership([]);
        }
        else OfficerDeath.Resolve(world, 12, OfficerDeathCause.Natural, new() { Military = military, Personnel = Geography }, [], false);
        state.Commit(world);
        engine = Engine(state, military);
        var saved = engine.CaptureStableState();
        Assert.Equal(13, Assert.Single(saved.Units).CommanderId);
        Assert.Equal(ArrivalEstimateStatus.Known,
            new MilitaryArrivalForecast(saved, military, Geography.RegionCities, TreasureRulebook.Empty).Estimate(id).Status);
        var restored = Engine(WorldState.Restore(saved), military);
        var result = Advance(engine);
        EventAssert.Equal(result.Events, Advance(restored).Events);
        StateAssert.Equal(engine.Snapshot, restored.Snapshot);
        var changes = result.Events.OfType<FacilityConstructionChangedEvent>().ToArray();
        Assert.Equal(started ? "progress" : "started", changes.First().Phase);
        Assert.Equal((started ? 540 : 0) + 24, changes.First().Durability);
        Assert.Equal(id, changes.First().Result!.Facility!.BuilderUnitId);
        Assert.Equal(started ? 0 : 1, changes.Count(e => e.Phase == "started"));
        Assert.DoesNotContain(changes, e => e.Phase == "cancelled");
        if (started) Assert.Single(changes, e => e.Phase == "completed");
        Assert.DoesNotContain(result.Events.OfType<ResourceChangedEvent>(), e => e.Reason == "facility-construction");
    }

    [Theory]
    [InlineData(99)]
    [InlineData(100)]
    public void ConstructionGrowthUsesIdentityOrderWithoutReselectingCappedMember(int leadership)
    {
        var world = WorldState.Create(new(190, 1, 1), 42,
            [new(1, 100) { LeaderId = 22 }],
            [new(1, 1, 20000, 600, 600, 100, 0, 0, 100, 0, 100)],
            [new(11, 1, 1, new(80, 80, 80, leadership), false),
             new(22, 1, 1, new(80, 80, 80, 99), false) { Status = OfficerStatus.Ruler }],
            controls: [new("player", 1, ControllerKind.Player)], corps: [new San9.Core.Domain.CorpsState(1, 1, 22, new(10000, 1000000)) { IsRoot = true }]);
        var military = CreateMilitary(members: 2);
        var engine = Engine(world, military);
        Assert.True(engine.Execute(Player, Command() with { OfficerIds = [22, 11] }).Submission.Accepted);
        var before = engine.CaptureStableState();
        Assert.Equal(22, Assert.Single(before.Units).CommanderId);
        before = before with { Simulation = before.Simulation with { RandomStreams =
        [
            new("military-construction-growth", 52),
            new("military-construction-growth-member", 52),
            new("military-construction-learning", 52)
        ] } };
        engine = Engine(WorldState.Restore(before), military);
        var restored = Engine(WorldState.Restore(before), military);

        var result = Advance(engine);
        var replayed = Advance(restored);

        Assert.Single(result.Events.OfType<FacilityConstructionChangedEvent>(), e => e.Phase == "started");
        Assert.DoesNotContain(result.Events.OfType<FacilityConstructionChangedEvent>(), e => e.Phase == "completed");
        StateAssert.Equal(engine.Snapshot, restored.Snapshot);
        EventAssert.Equal(result.Events, replayed.Events);
        Assert.Equal(11, Assert.Single(result.Events.OfType<TacticLearnedEvent>()).OfficerId);
        var growth = result.Events.OfType<OfficerAbilityGrownEvent>().ToArray();
        if (leadership == 99) Assert.Equal(11, Assert.Single(growth).OfficerId);
        else Assert.Empty(growth);
        Assert.Equal(99, engine.Snapshot.Officers.Single(p => p.Id == 22).BaseAbilities.Leadership);
        var random = new StableRandom(52);
        random.NextUInt64();
        Assert.Equal(leadership == 100 ? 52UL : random.State,
            engine.Snapshot.Simulation.RandomStreams.Single(s => s.Name == "military-construction-growth").State);
        random.NextUInt64();
        Assert.Equal(random.State, engine.Snapshot.Simulation.RandomStreams.Single(s => s.Name == "military-construction-learning").State);
    }

    [Theory]
    [InlineData("member", true)]
    [InlineData("force", true)]
    [InlineData("treasure", true)]
    [InlineData("nonmember", false)]
    [InlineData("buried", false)]
    public void ConstructionTechnologyAndDiscountUseOnlyEligibleProviders(string grant, bool accepted)
    {
        var world = WorldState.Create(new(190, 1, 1), 42,
            [new(1, 100) { ProvidedTactics = grant == "force" ? [19, 20] : [] }],
            [new(1, 1, 20000, 600, 600, 100, 0, 0, 100, 0, 100)],
            [new(11, 1, 1, new(70, 70, 70, 70), false) { LearnedTactics = grant == "member" ? [19, 20] : [] },
                new(12, 1, 1, new(70, 70, 70, 70), false) { LearnedTactics = grant == "nonmember" ? [19, 20] : [] }],
            treasures: [new(1, grant == "buried" ? new RegionTreasurePlacement(1) : new OfficerTreasurePlacement(grant == "nonmember" ? 12 : 11)),
                new(2, grant == "buried" ? new RegionTreasurePlacement(1) : new OfficerTreasurePlacement(grant == "nonmember" ? 12 : 11))],
            controls: [new("player", 1, ControllerKind.Player)], corps: [new San9.Core.Domain.CorpsState(1, 1, null, new(10000, 1000000)) { IsRoot = true }]);
        var treasures = new TreasureRulebook([new(1, default, 0) { TacticId = grant is "treasure" or "buried" or "nonmember" ? 19 : null },
            new(2, default, 0) { TacticId = grant is "treasure" or "buried" or "nonmember" ? 20 : null }]);
        var engine = new SimulationEngine(world, EconomyRulebook.Empty, Geography, treasures, military: CreateMilitary(needsTechnology: true));
        var before = engine.Snapshot;
        uint money = engine.Snapshot.Corps.Single(c => c.IsRoot).Treasury.Money;
        var result = engine.Execute(Player, Command());
        Assert.Equal(accepted, result.Submission.Accepted);
        if (accepted)
        {
            Assert.Equal(money - 666, engine.Snapshot.Corps.Single(c => c.IsRoot).Treasury.Money);
            Advance(engine);
            Assert.NotNull(engine.Snapshot.Settlements.Single(s => s.Id == 8000).Facility!.BuilderUnitId);
            Assert.True(engine.Snapshot.Officers.Single(p => p.Id == 11).TacticProficiencies[6] > 0);
            Assert.Equal(0, engine.Snapshot.Officers.Single(p => p.Id == 12).TacticProficiencies[6]);
        }
        else
        {
            Assert.Equal(CommandRejection.TacticUnavailable, result.Submission.Rejection);
            StateAssert.Equal(before, engine.Snapshot);
        }
    }

    [Fact]
    public void ConstructionMovesStartsAndCompletesOnceAndRestorePreservesUnfinishedWork()
    {
        var engine = Engine();
        var command = Command();
        var submitted = engine.Execute(Player, command);
        Assert.True(submitted.Submission.Accepted);
        Assert.Equal(9000u, engine.Snapshot.Corps.Single(c => c.IsRoot).Treasury.Money);
        Assert.DoesNotContain(engine.Snapshot.Settlements, s => s.Id == 8000);
        Assert.False(engine.Execute(Player, command).Submission.Accepted);
        var first = Advance(engine);
        Assert.Single(first.Events.OfType<FacilityConstructionChangedEvent>(), e => e.Phase == "started");
        var unfinished = engine.Snapshot.Settlements.Single(s => s.Id == 8000);
        Assert.NotNull(unfinished.Facility!.BuilderUnitId);
        Assert.False(unfinished.CanHostPersons);
        Assert.InRange(unfinished.Durability, 1, 599);
        var restored = Engine(WorldState.Restore(engine.CaptureStableState()));
        int completed = 0;
        for (int i = 0; i < 3; i++)
        {
            var actual = Advance(engine);
            EventAssert.Equal(actual.Events, Advance(restored).Events);
            completed += actual.Events.OfType<FacilityConstructionChangedEvent>().Count(e => e.Phase == "completed");
        }
        Assert.Equal(1, completed);
        Assert.Empty(engine.Snapshot.Units);
        var facility = engine.Snapshot.Settlements.Single(s => s.Id == 8000);
        Assert.Equal(600, facility.Durability);
        Assert.Null(facility.Facility!.BuilderUnitId);
        Assert.True(facility.CanHostPersons);
        Assert.Equal(10000u, facility.Soldiers);
        Assert.Equal(8000, engine.Snapshot.Officers.Single().SettlementId);
        Assert.Equal(new WorldPosition(17, 2), Military.Place(facility).Position);
    }

    [Fact]
    public void NewOrdersCancelUnfinishedFacilityWithoutRefundAndAllowReconstruction()
    {
        var engine = Engine();
        Assert.True(engine.Execute(Player, Command()).Submission.Accepted);
        Advance(engine);
        var result = engine.Execute(Player, new OrderUnitCommand(Guid.NewGuid(), 1, engine.Snapshot.Simulation.NextSequence, 0,
            new(MilitaryOrderKind.Return, null, 1)));
        Assert.True(result.Submission.Accepted);
        Assert.Single(result.Events.OfType<FacilityConstructionChangedEvent>(), e => e.Phase == "cancelled");
        Assert.True(engine.Snapshot.Settlements.Single(s => s.Id == 8000).IsDestroyed);
        Assert.Equal(9000u, engine.Snapshot.Corps.Single(c => c.IsRoot).Treasury.Money);
        Advance(engine);
        Assert.Empty(engine.Snapshot.Units);
        Assert.True(engine.Execute(Player, Command(engine.Snapshot.Simulation.NextSequence)).Submission.Accepted);
        Advance(engine);
        Assert.False(engine.Snapshot.Settlements.Single(s => s.Id == 8000).IsDestroyed);
        Assert.Equal(8000u, engine.Snapshot.Corps.Single(c => c.IsRoot).Treasury.Money);
    }

    [Theory]
    [InlineData(UnitCondition.HighSpirits, 100, 10)]
    [InlineData(UnitCondition.Confused, 100, 0)]
    [InlineData(UnitCondition.Confused, 2, 9)]
    [InlineData(UnitCondition.NoFormation, 100, 0)]
    public void ConstructionUsesConditionAfterDailyCountdown(UnitCondition condition, int days, int workDays)
    {
        var engine = Engine();
        Assert.True(engine.Execute(Player, Command()).Submission.Accepted);
        Advance(engine);
        var saved = engine.CaptureStableState();
        int before = saved.Settlements.Single(s => s.Id == 8000).Durability;
        var changed = Engine(WorldState.Restore(saved with { Units = saved.Units.Select(u => u with
            { Condition = condition, ConditionDaysRemaining = days }).ToImmutableArray() }));
        var events = Advance(changed).Events;
        Assert.Equal(workDays, events.OfType<FacilityConstructionChangedEvent>().Count(e => e.Phase == "progress"));
        Assert.Equal(before + workDays * 30, changed.Snapshot.Settlements.Single(s => s.Id == 8000).Durability);
    }

    [Fact]
    public void DemolishingUnfinishedFacilityReturnsItsBuilder()
    {
        var engine = Engine();
        Assert.True(engine.Execute(Player, Command()).Submission.Accepted);
        Advance(engine);
        Assert.True(engine.Execute(Player, new DemolishFacilityCommand(Guid.NewGuid(), 1,
            engine.Snapshot.Simulation.NextSequence, 8000)).Submission.Accepted);
        Assert.Equal(new(MilitaryOrderKind.Return, null, 1), engine.Snapshot.Units.Single().Order);
        Assert.Null(engine.Snapshot.Settlements.Single(s => s.Id == 8000).Facility!.BuilderUnitId);
        Assert.True(engine.Snapshot.Settlements.Single(s => s.Id == 8000).IsDestroyed);
        Assert.DoesNotContain(Advance(engine).Events.OfType<FacilityConstructionChangedEvent>(), e => e.Phase == "completed");
    }

    [Fact]
    public void LossOfConstructionUnitToStarvationRemovesItsUnfinishedFacility()
    {
        var engine = Engine();
        Assert.True(engine.Execute(Player, Command()).Submission.Accepted);
        var saved = engine.CaptureStableState();
        var starving = Engine(WorldState.Restore(saved with
        {
            Corps = saved.Corps.Select(f => f with { Treasury = f.Treasury with { Food = 0 } }).ToImmutableArray(),
            Units = saved.Units.Select(u => u with { Morale = 30 }).ToImmutableArray()
        }));
        var result = Advance(starving);
        Assert.Empty(starving.Snapshot.Units);
        Assert.Single(result.Events.OfType<FacilityConstructionChangedEvent>(), e => e.Phase == "cancelled");
        Assert.True(starving.Snapshot.Settlements.Single(s => s.Id == 8000).IsDestroyed);
    }

    [Fact]
    public void DomesticRepairCannotCompleteUnfinishedWorkButRepairsTheFinishedFacilityNormally()
    {
        var engine = Engine();
        Assert.True(engine.Execute(Player, Command()).Submission.Accepted);
        Advance(engine);
        var before = engine.Snapshot;
        var repair = new DevelopCommand(Guid.NewGuid(), 1, engine.Snapshot.Simulation.NextSequence,
            new(1, 8000, [11], DomesticActivity.Repair));
        var rejected = engine.Execute(Player, repair);
        Assert.False(rejected.Submission.Accepted);
        Assert.Equal(DevelopmentRejection.UnsupportedActivity, rejected.Development!.Value.Rejection);
        StateAssert.Equal(before, engine.Snapshot);
        for (int i = 0; i < 3; i++) Advance(engine);
        var saved = engine.CaptureStableState();
        var damaged = Engine(WorldState.Restore(saved with
        {
            Settlements = saved.Settlements.Select(s => s.Id == 8000 ? s with { Durability = 599 } : s).ToImmutableArray()
        }));
        var result = damaged.Execute(Player, repair with { CommandId = Guid.NewGuid(), Sequence = damaged.Snapshot.Simulation.NextSequence });
        Assert.True(result.Submission.Accepted);
        Assert.Equal(600, damaged.Snapshot.Settlements.Single(s => s.Id == 8000).Durability);
        Assert.DoesNotContain(result.Events, e => e is FacilityConstructionChangedEvent or UnitAbsorbedEvent);
    }

    [Fact]
    public void NonHostingStructureReturnsItsWorkforceToTheServiceCity()
    {
        var engine = Engine(military: CreateMilitary(hostsPeople: false));
        Assert.True(engine.Execute(Player, Command()).Submission.Accepted);
        var events = new List<DomainEvent>();
        for (int i = 0; i < 4; i++) events.AddRange(Advance(engine).Events);
        Assert.Single(events.OfType<FacilityConstructionChangedEvent>(), e => e.Phase == "completed");
        Assert.DoesNotContain(events.OfType<UnitAbsorbedEvent>(), e => e.SettlementId == 8000);
        Assert.Single(events.OfType<UnitAbsorbedEvent>(), e => e.SettlementId == 1);
        Assert.Equal(20000u, engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers);
        var facility = engine.Snapshot.Settlements.Single(s => s.Id == 8000);
        Assert.Equal(600, facility.Durability);
        Assert.False(facility.CanHostPersons);
        Assert.Equal(0u, facility.Soldiers);
        Assert.Empty(engine.Snapshot.Units);
    }

    [Fact]
    public void TechnologyIsRequiredDiscountUsesParticipantsAndLossCancelsUnfinishedWork()
    {
        var rules = CreateMilitary(needsTechnology: true);
        var engine = Engine(military: rules);
        var hash = engine.Snapshot;
        Assert.Equal(CommandRejection.TacticUnavailable, engine.Execute(Player, Command()).Submission.Rejection);
        StateAssert.Equal(hash, engine.Snapshot);
        var initial = engine.CaptureStableState();
        engine = Engine(WorldState.Restore(initial with { Forces = initial.Forces.Select(f => f with { ProvidedTactics = [19, 20] }).ToImmutableArray() }), rules);
        Assert.True(engine.Execute(Player, Command()).Submission.Accepted);
        Assert.Equal(9334u, engine.Snapshot.Corps.Single(c => c.IsRoot).Treasury.Money);
        Advance(engine);
        var saved = engine.CaptureStableState();
        engine = Engine(WorldState.Restore(saved with { Forces = saved.Forces.Select(f => f with { ProvidedTactics = [19] }).ToImmutableArray() }), rules);
        var result = Advance(engine);
        Assert.Single(result.Events.OfType<FacilityConstructionChangedEvent>(), e => e.Phase == "cancelled");
        Assert.Empty(engine.Snapshot.Units);
        var response = Assert.Single(result.Events.OfType<UnitPolicyRespondedEvent>(), e => e.Response == UnitPolicyResponse.ConstructionAborted);
        Assert.Equal(8000, response.PreviousPlaceId); Assert.Equal(1, response.HomeId);
        Assert.Contains(result.Events.OfType<UnitAbsorbedEvent>(), e => e.SettlementId == 1);
        Assert.True(engine.Snapshot.Settlements.Single(s => s.Id == 8000).IsDestroyed);
        Assert.Equal(9334u, engine.Snapshot.Corps.Single(c => c.IsRoot).Treasury.Money);
    }

    [Theory]
    [InlineData("position")]
    [InlineData("type")]
    [InlineData("region")]
    [InlineData("members")]
    [InlineData("soldiers")]
    [InlineData("funds")]
    [InlineData("acted")]
    public void InvalidConstructionLeavesResourcesPeopleAndSequenceUnchanged(string invalid)
    {
        var engine = Engine();
        var saved = engine.CaptureStableState();
        if (invalid == "funds")
            engine = Engine(WorldState.Restore(saved with { Corps = saved.Corps.Select(f => f with { Treasury = f.Treasury with { Money = 999 } }).ToImmutableArray() }));
        if (invalid == "acted")
            engine = Engine(WorldState.Restore(saved with { Officers = saved.Officers.Select(p => p with { Acted = true }).ToImmutableArray() }));
        var command = invalid switch
        {
            "position" => Command() with { Position = new(16, 2) },
            "type" => Command() with { FacilityTypeId = 0 },
            "region" => Command() with { RegionId = 1 },
            "members" => Command() with { OfficerIds = [11, 11] },
            "soldiers" => Command() with { Soldiers = 20001 },
            _ => Command()
        };
        var before = engine.Snapshot;
        var result = engine.Execute(Player, command);
        Assert.False(result.Submission.Accepted);
        StateAssert.Equal(before, engine.Snapshot);
        Assert.DoesNotContain(result.Events, e => e is UnitDeployedEvent or FacilityConstructionChangedEvent or ResourceChangedEvent);
    }

    [Fact]
    public void LossOfParentCityCancelsWorkWithoutCompletionOrRefund()
    {
        var engine = Engine();
        Assert.True(engine.Execute(Player, Command()).Submission.Accepted);
        Advance(engine);
        var saved = engine.CaptureStableState();
        engine = Engine(WorldState.Restore(saved with
        {
            Settlements = saved.Settlements.Select(s => s.Id == 1 ? s with { Durability = 0 } : s).ToImmutableArray()
        }));
        var result = Advance(engine);
        Assert.Single(result.Events.OfType<FacilityConstructionChangedEvent>(), e => e.Phase == "cancelled");
        Assert.DoesNotContain(result.Events.OfType<FacilityConstructionChangedEvent>(), e => e.Phase == "completed");
        Assert.True(engine.Snapshot.Settlements.Single(s => s.Id == 8000).IsDestroyed);
        Assert.Equal(new(MilitaryOrderKind.Return, null, 1), engine.Snapshot.Units.Single().Order);
        Assert.Equal(9000u, engine.Snapshot.Corps.Single(c => c.IsRoot).Treasury.Money);
        var waiting = engine.CaptureStableState();
        engine = Engine(WorldState.Restore(waiting with
        {
            Settlements = waiting.Settlements.Select(s => s.Id == 1 ? s with { Durability = 100 } : s).ToImmutableArray()
        }));
        var returned = Advance(engine);
        Assert.Empty(engine.Snapshot.Units);
        Assert.True(engine.Snapshot.Settlements.Single(s => s.Id == 8000).IsDestroyed);
        Assert.DoesNotContain(returned.Events.OfType<FacilityConstructionChangedEvent>(), e => e.Phase is "started" or "completed");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnfinishedFacilityRejectsAttackAndStaleOrdersWithoutTakingDamage(bool attacksWalls)
    {
        var rules = CreateMilitary(attacksWalls: attacksWalls);
        var engine = Engine(military: rules);
        Assert.True(engine.Execute(Player, Command()).Submission.Accepted);
        Advance(engine);
        var saved = engine.CaptureStableState();
        engine = Engine(WorldState.Restore(saved with
        {
            Forces = saved.Forces.ToImmutableArray().Add(new(2, 100) { LeaderId = 21 }),
            Corps = [.. saved.Corps, new(2, 2, 21, new(10000, 10000)) { IsRoot = true }],
            Settlements = saved.Settlements.ToImmutableArray().Add(new(2, 2, 0, 600, 600, 100, 0, 0, 100, 0, 100)),
            Officers = saved.Officers.ToImmutableArray().Add(new(21, 2, null, new(100, 100, 100, 100), false)
                { UnitId = 1, Status = OfficerStatus.Ruler }),
            Units = saved.Units.Select(u => u with { Condition = UnitCondition.Confused, ConditionDaysRemaining = 100 }).ToImmutableArray()
                .Add(new(1, 2, new(19, 2), 10000) { FormationId = 1, Morale = 100,
                    MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(21, BattleRank.Front)),
                    Order = new(MilitaryOrderKind.AttackSettlement, null, 8000) }),
            Simulation = saved.Simulation with { NextUnitId = 2, NextCorpsId = 3 }
        }), rules);
        var controlled = engine.CaptureStableState();
        engine = Engine(WorldState.Restore(controlled with
        {
            Simulation = controlled.Simulation with { Controls = [new("player", 2, ControllerKind.Player)] }
        }), rules);
        var before = engine.Snapshot;
        var rejected = engine.Execute(Player, new OrderUnitCommand(Guid.NewGuid(), 2,
            engine.Snapshot.Simulation.NextSequence, 1, new(MilitaryOrderKind.AttackSettlement, null, 8000)));
        Assert.False(rejected.Submission.Accepted);
        StateAssert.Equal(before, engine.Snapshot);
        var events = Advance(engine).Events;
        var facility = engine.Snapshot.Settlements.Single(s => s.Id == 8000);
        Assert.False(facility.IsDestroyed);
        Assert.Equal(saved.Settlements.Single(s => s.Id == 8000).Durability, facility.Durability);
        Assert.DoesNotContain(events.OfType<SettlementCapturedEvent>(), e => e.SettlementId == 8000);
        Assert.DoesNotContain(events.OfType<BattleDamageEvent>(), e => e.SettlementId == 8000);
        Assert.NotNull(facility.Facility!.BuilderUnitId);
        Assert.DoesNotContain(engine.Snapshot.Units, u => u.Id == 1);
        Assert.Contains(events.OfType<UnitAbsorbedEvent>(), e => e.UnitId == 1 && e.SettlementId == 2);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CompletedWorkOnlyDisappearsAtZeroDurabilityWithoutCaptureBenefits(bool attacksWalls)
    {
        var rules = CreateMilitary(hostsPeople: false, attacksWalls: attacksWalls);
        var engine = Engine(military: rules);
        Assert.True(engine.Execute(Player, Command()).Submission.Accepted);
        for (int i = 0; i < 4; i++) Advance(engine);
        Assert.True(engine.Execute(Player, new DemolishFacilityCommand(Guid.NewGuid(), 1,
            engine.Snapshot.Simulation.NextSequence, 8000)).Submission.Accepted);
        Assert.True(engine.Snapshot.Settlements.Single(s => s.Id == 8000).IsDestroyed);
        Assert.True(engine.Execute(Player, Command(engine.Snapshot.Simulation.NextSequence)).Submission.Accepted);
        for (int i = 0; i < 4; i++) Advance(engine);
        Assert.False(engine.Snapshot.Settlements.Single(s => s.Id == 8000).IsDestroyed);
        var saved = engine.CaptureStableState();
        engine = Engine(WorldState.Restore(saved with
        {
            Forces = saved.Forces.ToImmutableArray().Add(new(2, 100) { LeaderId = 21 }),
            Corps = [.. saved.Corps, new(2, 2, 21, new(10000, 10000)) { IsRoot = true }],
            Settlements = saved.Settlements.ToImmutableArray().Add(new(2, 2, 0, 600, 600, 100, 0, 0, 100, 0, 100)),
            Officers = saved.Officers.ToImmutableArray().Add(new(21, 2, null, new(100, 100, 100, 100), false)
                { UnitId = 1, Status = OfficerStatus.Ruler }),
            Units = [new(1, 2, new(19, 2), 10000) { FormationId = 1, Morale = 50,
                MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(21, BattleRank.Front)),
                Order = new(MilitaryOrderKind.AttackSettlement, null, 8000) }],
            Simulation = saved.Simulation with { NextUnitId = 2, NextCorpsId = 3 }
        }), rules);
        var events = new List<DomainEvent>();
        for (int i = 0; i < 3; i++) events.AddRange(Advance(engine).Events);
        var facility = engine.Snapshot.Settlements.Single(s => s.Id == 8000);
        Assert.Equal(attacksWalls, facility.IsDestroyed);
        Assert.Equal(attacksWalls ? 0 : 600, facility.Durability);
        Assert.Equal(attacksWalls ? null : (int?)1, facility.OwnerId);
        Assert.Equal(attacksWalls ? 1 : 0, events.OfType<FacilityDestroyedEvent>().Count());
        Assert.Empty(events.OfType<SettlementCapturedEvent>());
        Assert.DoesNotContain(events.OfType<ResourceChangedEvent>(), e => e.Reason == "settlement-captured");
        int finalMorale = attacksWalls ? Assert.Single(events.OfType<UnitAbsorbedEvent>(), e => e.UnitId == 1).Result.Morale
            : Assert.Single(engine.Snapshot.Units).Morale;
        Assert.Equal(50 - events.OfType<PeriodicMoraleLostEvent>().Sum(e => e.PreviousMorale - e.Morale), finalMorale);
        Assert.Equal(10000u, engine.Snapshot.Corps.Single(f => f.IsRoot && f.OwnerId == 2).Treasury.Money);
        Assert.Equal(8000u, engine.Snapshot.Corps.Single(f => f.IsRoot && f.OwnerId == 1).Treasury.Money);
        var restored = Engine(WorldState.Restore(engine.CaptureStableState()), rules);
        EventAssert.Equal(Advance(engine).Events, Advance(restored).Events);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AttackBeforeCompletionPausesWorkUntilDisengagedOrRemovesSiteOnDefeat(bool defeated)
    {
        var engine = Engine();
        Assert.True(engine.Execute(Player, Command()).Submission.Accepted);
        Advance(engine);
        var saved = engine.CaptureStableState();
        engine = Engine(WorldState.Restore(saved with
        {
            Forces = saved.Forces.ToImmutableArray().Add(new(2, 100) { LeaderId = 21 }),
            Corps = [.. saved.Corps, new(2, 2, 21, new(10000, 10000)) { IsRoot = true }],
            Officers = saved.Officers.ToImmutableArray().Add(new(21, 2, null, new(100, 100, 100, 100), false)
                { UnitId = 1, Status = OfficerStatus.Ruler }),
            Settlements = saved.Settlements.Select(s => s.Id == 8000 ? s with { Durability = 599 } : s).ToImmutableArray()
                .Add(new(2, 2, 0, 600, 600, 100, 0, 0, 100, 0, 100)),
            Units = saved.Units.Select(u => defeated ? u with { Soldiers = 1 } : u).ToImmutableArray()
                .Add(new(1, 2, new(12, 2), 10000) { FormationId = 1, Morale = 100,
                    MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(21, BattleRank.Front)),
                    Order = new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = 0 } }),
            Simulation = saved.Simulation with { NextUnitId = 2, NextCorpsId = 3 }
        }));
        var events = Advance(engine).Events;
        if (!defeated)
        {
            Assert.NotEmpty(events.OfType<BattleDamageEvent>());
            Assert.True(engine.Snapshot.Units.Single(u => u.Id == 0).PassiveEngagement);
            Assert.Empty(events.OfType<FacilityConstructionChangedEvent>());
            Assert.Equal(599, engine.Snapshot.Settlements.Single(s => s.Id == 8000).Durability);
            var paused = engine.CaptureStableState();
            engine = Engine(WorldState.Restore(paused with
            {
                Units = paused.Units.Select(u => u.Id == 1 ? u with
                    { Position = new(25, 2), Order = null, ContactTarget = null, Lookahead = null } : u).ToArray()
            }));
            Assert.Single(Advance(engine).Events.OfType<FacilityConstructionChangedEvent>(), e => e.Phase == "completed");
            Assert.Equal(8000, engine.Snapshot.Officers.Single(o => o.Id == 11).SettlementId);
            return;
        }
        Assert.DoesNotContain(engine.Snapshot.Units, u => u.Id == 0);
        Assert.Single(events.OfType<FacilityConstructionChangedEvent>(), e => e.Phase == "cancelled");
        Assert.DoesNotContain(events.OfType<FacilityConstructionChangedEvent>(), e => e.Phase == "completed");
        Assert.Empty(events.OfType<SettlementCapturedEvent>());
        var site = engine.Snapshot.Settlements.Single(s => s.Id == 8000);
        Assert.True(site.IsDestroyed);
        Assert.Null(site.Facility!.BuilderUnitId);
        Assert.DoesNotContain(Advance(engine).Events.OfType<FacilityConstructionChangedEvent>(), e => e.Phase == "cancelled");
    }
}
