using System.Collections.Immutable;
using San9.Application.AI;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests.AI.Military;

public sealed partial class MilitaryPlannerTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void ExplicitAttackBuildingPrecedesFallbackCities(int target)
    {
        var basis = Fixture();
        var content = basis with
        {
            Settlements = [.. basis.Settlements, basis.Settlements[1] with { Id = 3, Kind = SettlementKind.Facility, X = 13, Y = 2 }],
            RegionCityIds = new(basis.RegionCityIds) { [3] = 2 },
            RegionNameKeys = new(basis.RegionNameKeys) { [3] = "target" },
            Military = basis.Military! with { Places = basis.Military.Places.Add(new(3, new(67, 12), new(1, 1))
                { Combat = basis.Military.Places[1].Combat }) }
        };
        var h = new Harness(content);
        AssertAttackAlignmentCommandAvailable(content, h.Engine, 20000, target);
        Assert.Equal(1, h.Military.Run(AiWork.Attack, 1, h.State,
            new(1, AiMode.TargetSettlement, null, target)).Submitted);
        Assert.Equal(target, Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands)).Order.SettlementId);
    }

    [Theory]
    [InlineData(10000u, 1)]
    [InlineData(1000u, 0)]
    public void AttackStrengthKeepsWeakCityNegativeContribution(uint weakTroops, int expected)
    {
        var basis = AttackAlignmentReserveContent(false, 40000);
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 3 ? s with { Soldiers = weakTroops, Morale = 100 } : s).ToArray(),
            Officers = basis.Officers.Select(p => p.State.Id == 12 ? p with { State = p.State with { SettlementId = 3 } } : p).ToArray()
        };
        content.Validate();
        var h = new Harness(content);
        AssertAttackAlignmentCommandAvailable(content, h.Engine, 20000);
        Assert.Equal(expected, h.Run(AiWork.Attack, 1).Submitted);
    }

    [Theory]
    [InlineData(false, 26000u, 0u)]
    [InlineData(true, 26000u, 0u)]
    [InlineData(false, 35000u, 0u)]
    [InlineData(true, 35000u, 0u)]
    [InlineData(false, 35001u, 20000u)]
    [InlineData(true, 35001u, 20000u)]
    [InlineData(false, 40000u, 20000u)]
    [InlineData(true, 40000u, 20000u)]
    public void CityAndPassStrengthExcludeTheGarrisonReservedByAllocation(bool pass, uint troops, uint deployed)
    {
        var content = AttackAlignmentReserveContent(pass, troops);
        content.Validate();
        var h = new Harness(content);
        AssertAttackAlignmentCommandAvailable(content, h.Engine, Math.Min(troops - 10000, 20000));
        Assert.Equal(deployed == 0 ? 0 : 1, h.Run(AiWork.Attack, 1).Submitted);
        if (deployed == 0) Assert.Empty(h.Commands);
        else Assert.Equal(deployed, Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands)).Soldiers);
        Assert.Equal(troops - deployed, h.Engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers);
    }

    [Theory]
    [InlineData(false, 499u, 0)]
    [InlineData(false, 500u, 1)]
    [InlineData(true, 499u, 1)]
    [InlineData(true, 500u, 1)]
    public void OrdinaryAttackOwnsTheFiveHundredMoneyGate(bool request, uint money, int expected)
    {
        var basis = AttackAlignmentRequest(Fixture());
        var content = basis with { Information = basis.Information with { Corps = basis.Information.Corps.Select(c => c.Id == 1
            ? c with { Treasury = c.Treasury with { Money = money } } : c).ToArray() } };
        var h = new Harness(content, w => w with { Simulation = w.Simulation with { AttackRequests = [new(1, 3, 2, 2, 19)] } });
        AssertAttackAlignmentCommandAvailable(content, h.Engine, 20000);
        Assert.Equal(expected, h.Run(request ? AiWork.FulfillRequest : AiWork.Attack, 1).Submitted);
    }

    [Theory]
    [InlineData(AiWork.Attack, 2, 1)]
    [InlineData(AiWork.Attack, 3, 2)]
    [InlineData(AiWork.Attack, 4, 2)]
    [InlineData(AiWork.FulfillRequest, 2, 1)]
    [InlineData(AiWork.FulfillRequest, 3, 2)]
    [InlineData(AiWork.FulfillRequest, 4, 2)]
    public void AttackCompanionBudgetCountsPeopleAfterTakingCommander(AiWork work, int available, int expected)
    {
        var content = Fixture(available);
        if (work == AiWork.FulfillRequest) content = AttackAlignmentRequest(content);
        var h = new Harness(content, w => work == AiWork.FulfillRequest ? w with
            { Simulation = w.Simulation with { AttackRequests = [new(1, 3, 2, 2, 19)] } } : w);
        Assert.Equal(1, h.Run(work, 1).Submitted);
        Assert.Equal(expected, Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands)).OfficerIds.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NoAttackTargetDoesNotStartIndependentConstruction(bool unbuilt)
    {
        var basis = unbuilt ? AttackAlignmentConstruction() : Fixture();
        var content = basis with { Information = basis.Information with { Relations = [new(1, 2, 100)] } };
        var h = new Harness(content);
        if (unbuilt) AssertAttackAlignmentConstructionAvailable(content, h.Engine, 3, 700, new(27, 7));
        Assert.Equal(0, h.Run(AiWork.Attack).Submitted);
        Assert.Empty(h.Commands);
    }

    [Theory]
    [InlineData(ControllerKind.Player, SettlementKind.City, 30000u, 14, true)]
    [InlineData(ControllerKind.Player, SettlementKind.Facility, 30000u, 14, true)]
    [InlineData(ControllerKind.Player, SettlementKind.Facility, 30000u, 15, false)]
    [InlineData(ControllerKind.Automatic, SettlementKind.City, 30000u, 0, false)]
    [InlineData(ControllerKind.Automatic, SettlementKind.Facility, 49999u, 0, false)]
    [InlineData(ControllerKind.Automatic, SettlementKind.City, 50000u, 39, true)]
    [InlineData(ControllerKind.Automatic, SettlementKind.City, 50000u, 40, false)]
    public void BarbarianRollDependsOnTheDefendingForceAndNotTheBuilding(
        ControllerKind controller, SettlementKind kind, uint soldiers, int roll, bool attack)
    {
        var basis = Fixture();
        var content = basis with
        {
            Forces = basis.Forces.Select(f => f.Id == 1 ? f with
                { IsBarbarian = true, FormationGrants = [new(400, FormationGrantCondition.Barbarian)] } : f).ToArray(),
            Information = basis.Information with { Relations = [new(1, 2, 50)] },
            Military = basis.Military! with
            {
                Formations = basis.Military.Formations.Select(f => f.Id == 400 ? f with { IsCommon = false } : f).ToImmutableArray()
            }
        };
        int draws = 0;
        var h = new Harness(content, w => BarbarianSource(controller == ControllerKind.Player ? PlayerOpponent(w) : w) with
        {
            Settlements = w.Settlements.Select(s => s.Id == 2 ? s with { Kind = kind, Soldiers = soldiers }
                : s with { Soldiers = 200000 }).ToArray()
        }, draw: maximum => maximum == 100 && draws++ == 0 ? roll : 0);
        int submitted = h.Run(AiWork.Attack).Submitted;
        Assert.Equal(attack, submitted > 0);
        if (attack && soldiers == 50000) Assert.Equal(5, submitted);
        Assert.Equal(controller == ControllerKind.Player || soldiers >= 50000, draws > 0);
    }

    [Fact]
    public void RejectedConstructionDoesNotReopenTheSameAssault()
    {
        var h = new Harness(AttackAlignmentConstruction(), rejectCommand: command => command is ConstructFacilityCommand);
        var result = h.Run(AiWork.Attack, 3);
        Assert.IsType<ConstructFacilityCommand>(Assert.Single(h.Commands));
        Assert.Equal((1, 0), (result.Rejected, result.Submitted));
    }

    [Fact]
    public void TemporaryContactDoesNotReleaseAnOrderedConstructionSite()
    {
        var content = AttackAlignmentConstruction();
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with
            {
                Units = [enemy.Units[0] with
                {
                    FormationId = 600, Position = new(7, 12), Soldiers = 1000,
                    Order = EnemyConstruction(), ContactTarget = new(1, true)
                }]
            };
        });
        var view = new San9.Application.Presentation.StrategySnapshot(content, h.Engine.Snapshot);
        Assert.Empty(ConstructionLocations.Read(view, 1, 700));
        Assert.True(h.Run(AiWork.Attack, 3).Submitted > 0);
        Assert.All(h.Commands.Cast<DeployUnitCommand>(), c => Assert.Equal(2, c.Order.SettlementId));
    }

    [Fact]
    public void OrdinaryUnitCrossingTheRegionDoesNotBlockTheEmptyConstructionSite()
    {
        var h = new Harness(AttackAlignmentConstruction(), w => w with
        {
            Units = [new(900, 1, new(37, 12), 1000)
            {
                CorpsId = 1, FormationId = 400, ServicePlaceId = 1, CommanderId = 2,
                Order = new(MilitaryOrderKind.Move, new(47, 12), null),
                MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(2, BattleRank.Middle))
            }],
            Officers = w.Officers.Select(p => p.Id == 2 ? p with { SettlementId = null, UnitId = 900 } : p).ToImmutableArray(),
            Simulation = w.Simulation with { NextUnitId = 901 }
        });
        Assert.Equal(1, h.Run(AiWork.Attack, 3).Submitted);
        Assert.Equal(3, Assert.IsType<ConstructFacilityCommand>(Assert.Single(h.Commands)).RegionId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BarbarianIdentityBlocksConstructionAndTransportInBothPublicPaths(bool construction)
    {
        var content = construction ? AttackAlignmentConstruction() : Logistics(25000);
        GameCommand command = construction
            ? new ConstructFacilityCommand(Guid.NewGuid(), 1, 0, 1, [1], 20000, 3, 700, new(27, 7))
            : new TransportUnitCommand(Guid.NewGuid(), 1, 0, 3, [2], 5000, 1);
        var ordinary = new Harness(content);
        Assert.Equal(CommandRejection.None, ordinary.Engine.GetPreparationEligibility(new("player"), command));
        Assert.True(ordinary.Engine.Execute(new("player"), command).Submission.Accepted);
        var h = new Harness(content, BarbarianSource);
        Assert.Equal(CommandRejection.UnsupportedCommand, h.Engine.GetPreparationEligibility(new("player"), command));
        Assert.Equal(CommandRejection.UnsupportedCommand, h.Engine.Execute(new("player"), command).Submission.Rejection);
        Assert.Empty(h.Engine.Snapshot.Units);
    }

    [Theory]
    [InlineData(44000u, 1, 0, false)]
    [InlineData(60000u, 1, 24, true)]
    [InlineData(60000u, 1, 25, false)]
    [InlineData(60000u, 2, 49, true)]
    [InlineData(60000u, 2, 50, false)]
    public void ConstructionConversionConsumesBothRouteEndpointsBeforeItsProbability(
        uint defenders, int intermediateCount, int draw, bool construct)
    {
        var basis = AttackAlignmentConstruction(intermediateCount);
        var content = basis with { Settlements = basis.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = defenders } : s).ToArray() };
        var h = new Harness(content, draw: _ => draw);
        int region = intermediateCount == 1 ? 3 : 4;
        var position = intermediateCount == 1 ? new WorldPosition(27, 7) : new(42, 7);
        AssertAttackAlignmentConstructionAvailable(content, h.Engine, region, 700, position);
        // The attack branch needs enough slots to cover the defenders with a real wave.
        Assert.True(h.Run(AiWork.Attack, 3).Submitted > 0);
        if (construct) Assert.Equal(region, Assert.IsType<ConstructFacilityCommand>(Assert.Single(h.Commands)).RegionId);
        else
        {
            Assert.All(h.Commands.Cast<DeployUnitCommand>(), c => Assert.Equal(2, c.Order.SettlementId));
            Assert.True(h.Commands.Cast<DeployUnitCommand>().Sum(c => (long)c.Soldiers) >= defenders * 6L / 10);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ConstructionConversionAndMapCandidatesDoNotRequireFriendlyParentCity(int city)
    {
        var basis = AttackAlignmentConstruction();
        var content = basis with { RegionCityIds = new(basis.RegionCityIds) { [3] = city } };
        var h = new Harness(content);
        var view = new San9.Application.Presentation.StrategySnapshot(content, h.Engine.Snapshot);
        Assert.Contains(ConstructionLocations.Read(view, 1, 700), s => s.RegionId == 3);
        var report = h.Run(AiWork.Attack, 1);
        Assert.Equal(1, report.Submitted);
        Assert.Equal(0, report.EmptyPlans);
        var command = Assert.IsType<ConstructFacilityCommand>(Assert.Single(h.Commands));
        Assert.Equal(3, command.RegionId);
        Assert.Equal(new(27, 7), command.Position);
        Assert.Single(h.Engine.Snapshot.Units);
    }

    [Fact]
    public void ConstructionConversionUsesTheRoutePrefixEndingAtTheInterceptingBuilding()
    {
        var basis = AttackAlignmentConstruction();
        var content = basis with
        {
            Settlements = [.. basis.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = 1000 } : s),
                basis.Settlements[1] with { Id = 3, X = 9, Soldiers = 60000, Kind = SettlementKind.Facility }],
            UnbuiltPlaces = [new(4, new(27, 7))],
            RegionCityIds = new() { [1] = 1, [2] = 2, [3] = 2, [4] = 1 },
            RegionNameKeys = new() { [1] = "one", [2] = "two", [3] = "intercepting", [4] = "unbuilt" },
            Military = basis.Military! with
            {
                Places = basis.Military.Places.Add(new(3, new(47, 7), new(1, 1))
                    { Combat = basis.Military.Places[1].Combat, FacilityTypeId = 700 }),
                ConstructionSites = [new(4, new(27, 7), [700])],
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 < 4 ? 1 : i % 20 < 8 ? 4 : i % 20 < 11 ? 3 : 2)).ToImmutableArray()
            }
        };
        var h = new Harness(content);
        AssertAttackAlignmentConstructionAvailable(content, h.Engine, 4, 700, new(27, 7));
        Assert.Equal(1, h.Run(AiWork.Attack, 1).Submitted);
        Assert.Equal(4, Assert.IsType<ConstructFacilityCommand>(Assert.Single(h.Commands)).RegionId);
    }

    [Theory]
    [InlineData(1000u, 2)]
    [InlineData(100000u, 3)]
    public void FailedSelectedTargetAllowsAnotherExecutableTargetFromTheSameCity(uint defenders, int target)
    {
        var basis = Fixture();
        var content = basis with
        {
            Settlements = [.. basis.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = defenders } : s),
                basis.Settlements[1] with { Id = 3, X = 13, Y = 13, Soldiers = 1000 }],
            CityConnections = [new(1, 2), new(2, 1), new(1, 3), new(3, 1)],
            RegionCityIds = new(basis.RegionCityIds) { [3] = 3 },
            RegionNameKeys = new(basis.RegionNameKeys) { [3] = "weaker" },
            Military = basis.Military! with { Height = 20, TerrainIds = Enumerable.Repeat(0, 400).ToImmutableArray(),

                Places = basis.Military.Places.Add(new(3, new(67, 67), new(1, 1)) { Combat = basis.Military.Places[1].Combat }),
                RegionIds = Enumerable.Range(0, 400).Select(i => (int?)(i / 20 >= 10 ? 3 : i % 20 < 10 ? 1 : 2)).ToImmutableArray() }
        };
        var h = new Harness(content);
        AssertAttackAlignmentCommandAvailable(content, h.Engine, 20000, 3);
        var other = new Harness(content);
        Assert.Equal(1, other.Military.Run(AiWork.Attack, 1, other.State, new(1, AiMode.TargetSettlement, null, 3)).Submitted);
        Assert.Equal(3, Assert.IsType<DeployUnitCommand>(Assert.Single(other.Commands)).Order.SettlementId);
        Assert.Equal(1, h.Military.Run(AiWork.Attack, 1, h.State, new(1, AiMode.TargetSettlement, null, 2)).Submitted);
        Assert.Equal(target, Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands)).Order.SettlementId);
    }

    [Theory]
    [InlineData(ConstructionDirection.None, false, false, 700)]
    [InlineData(ConstructionDirection.None, true, false, 700)]
    [InlineData(ConstructionDirection.Horizontal, true, false, 716)]
    [InlineData(ConstructionDirection.Vertical, true, false, 716)]
    [InlineData(ConstructionDirection.Horizontal | ConstructionDirection.Vertical, true, true, 711)]
    [InlineData(ConstructionDirection.Vertical, true, true, 712)]
    public void ConstructionShapePreferenceReadsItsOwnSitePermission(
        ConstructionDirection directions, bool prefer, bool elongated, int expected)
    {
        var basis = AttackAlignmentConstruction();
        var content = basis with
        {
            Officers = basis.Officers.Select(p => p.State.OwnerId == 1 ? p with { State = p.State with { LearnedTactics = [20] } } : p).ToArray(),
            Military = basis.Military! with
            {
                Tactics = [new(20, 6, TacticEffect.StoneFormation, 0, 0, 0, false, false, [])],
                Facilities = basis.Military.Facilities.Add(new(716, 2000, 100, new(3, 3), 0, true, false, false, 30000, 20, null, null, []))
                    .Add(new(711, 3000, 100, new(3, 1), 0, true, false, false, 30000, null, null, null, []))
                    .Add(new(712, 4000, 100, new(1, 3), 0, true, false, false, 30000, null, null, null, [])),
                ConstructionSites = [new(3, new(27, 7), elongated ? [700, 711, 712] : [700, 716]) { PreferenceDirections = directions }]
            }
        };
        var h = new Harness(content);
        AssertAttackAlignmentConstructionAvailable(content, h.Engine, 3, expected, new(27, 7));
        Assert.Equal(1, h.Run(AiWork.Attack, 1, prefer ? AiGroup.ReducedActivity : AiGroup.Unassigned).Submitted);
        Assert.Equal(expected, Assert.IsType<ConstructFacilityCommand>(Assert.Single(h.Commands)).FacilityTypeId);
    }

    [Fact]
    public void EmptyHorizontalPreferenceFallsBackToOrdinaryRatherThanTryingVertical()
    {
        var basis = AttackAlignmentConstruction();
        var content = basis with { Military = basis.Military! with
        {
            Facilities = basis.Military.Facilities.Add(new(712, 4000, 100, new(1, 3), 0, true, false, false, 30000, null, null, null, [])),
            ConstructionSites = [new(3, new(27, 7), [700, 712])
                { PreferenceDirections = ConstructionDirection.Horizontal | ConstructionDirection.Vertical }]
        } };
        var h = new Harness(content);
        Assert.Equal(1, h.Run(AiWork.Attack, 1, AiGroup.ReducedActivity).Submitted);
        Assert.Equal(700, Assert.IsType<ConstructFacilityCommand>(Assert.Single(h.Commands)).FacilityTypeId);
    }

    private static ScenarioInitialState AttackAlignmentReserveContent(bool pass, uint sourceTroops)
    {
        var basis = WaveFixture(12, 20000, personality: 2); // Exact 125% strength boundary.
        return basis with
        {
            Settlements = [.. basis.Settlements.Select(s => s.Id == 1 ? s with
                { Kind = pass ? SettlementKind.Facility : SettlementKind.City, Soldiers = sourceTroops } : s with { Soldiers = 20000 }),
                basis.Settlements[0] with { Id = 3, X = 1, Y = 2, Soldiers = 0, Morale = 0 }],
            CityConnections = pass ? [new(3, 2), new(2, 3)] : [new(1, 2), new(2, 1), new(3, 2), new(2, 3)],
            RegionCityIds = new() { [1] = pass ? 3 : 1, [2] = 2, [3] = 3 },
            RegionNameKeys = new() { [1] = "one", [2] = "two", [3] = "three" },
            AiPolicy = basis.AiPolicy with { Military = basis.AiPolicy.Military with { FortifiedFacilityIds = [700] } },
            Military = basis.Military! with
            {
                Facilities = [new(700, 0, 100, new(1, 1), 0, false, true, true, 500000, null, null, null, []),
                    new(702, 0, 100, new(1, 1), 0, false, true, true, 500000, null, null, null, [])],
                Places = basis.Military.Places.Select(p => p with { FacilityTypeId = p.Id == 1 && pass ? 700 : 702 })
                    .Append(new(3, new(7, 12), new(1, 1)) { Combat = basis.Military.Places[0].Combat, FacilityTypeId = 702 }).ToImmutableArray(),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i / 20 == 2 ? 3 : i % 20 < 10 ? 1 : 2)).ToImmutableArray()
            }
        };
    }

    private static ScenarioInitialState AttackAlignmentConstruction(int intermediates = 1)
    {
        var basis = WithConstruction(Fixture());
        return basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = 60000 } : s).ToArray(),
            AiPolicy = basis.AiPolicy with { Military = basis.AiPolicy.Military with { OrdinaryFacilityIds = [700] } },
            UnbuiltPlaces = intermediates == 1 ? basis.UnbuiltPlaces : [.. basis.UnbuiltPlaces, new(4, new(42, 7))],
            RegionCityIds = intermediates == 1 ? basis.RegionCityIds : new(basis.RegionCityIds) { [4] = 1 },
            RegionNameKeys = intermediates == 1 ? basis.RegionNameKeys : new(basis.RegionNameKeys) { [4] = "second-unbuilt" },
            Military = basis.Military! with
            {
                ConstructionSites = intermediates == 1 ? basis.Military.ConstructionSites : [new(4, new(42, 7), [700])],
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 < 4 ? 1 : i % 20 < 10
                    ? intermediates == 1 || i % 20 < 7 ? 3 : 4 : 2)).ToImmutableArray()
            }
        };
    }

    private static ScenarioInitialState AttackAlignmentRequest(ScenarioInitialState basis) => basis with
    {
        Forces = [.. basis.Forces, new(3, "requester", 3, 50) { LeaderId = 101 }],
        Settlements = [.. basis.Settlements, basis.Settlements[1] with { Id = 3, OwnerId = 3, CorpsId = 3, X = 17 }],
        Officers = [.. basis.Officers, new("requester", new(101, 3, 3, new(30, 30, 30, 30), false) { Status = OfficerStatus.Ruler })],
        RegionCityIds = new(basis.RegionCityIds) { [3] = 3 },
        RegionNameKeys = new(basis.RegionNameKeys) { [3] = "requester" },
        Information = basis.Information with { Corps = [.. basis.Information.Corps, new(3, 3, 101, new(1000, 1000)) { IsRoot = true }] },
        Military = basis.Military! with { Places = basis.Military.Places.Add(new(3, new(87, 7), new(1, 1))) }
    };

    private static void AssertAttackAlignmentCommandAvailable(ScenarioInitialState content, SimulationEngine engine, uint soldiers, int target = 2)
    {
        var command = new DeployUnitCommand(Guid.NewGuid(), 1, engine.Snapshot.Simulation.NextSequence, 1, [1], soldiers, 400,
            new(MilitaryOrderKind.AttackSettlement, null, target)) { ConfirmAttack = true };
        Assert.Equal(CommandRejection.None, engine.GetPreparationEligibility(new("player"), command));
        Assert.True(GameSession.EngineFactory(content)(WorldState.Restore(engine.Snapshot)).Execute(new("player"), command).Submission.Accepted);
    }

    private static void AssertAttackAlignmentConstructionAvailable(ScenarioInitialState content, SimulationEngine engine,
        int region, int facility, WorldPosition position)
    {
        var command = new ConstructFacilityCommand(Guid.NewGuid(), 1, engine.Snapshot.Simulation.NextSequence, 1, [1], 20000, region, facility, position);
        Assert.Equal(CommandRejection.None, engine.GetPreparationEligibility(new("player"), command));
        Assert.True(GameSession.EngineFactory(content)(WorldState.Restore(engine.Snapshot)).Execute(new("player"), command).Submission.Accepted);
    }
}
