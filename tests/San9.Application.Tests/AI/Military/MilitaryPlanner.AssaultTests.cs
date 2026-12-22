using System.Collections.Immutable;
using San9.Application.AI.Military.Campaigns;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests.AI.Military;

public sealed partial class AssaultMilitaryPlannerTests : MilitaryPlannerFixture
{
    private static ScenarioInitialState AssaultFixture(int waterEnd, int towerSpeed = 6, uint defenders = 1000)
    {
        var basis = WithNavalFormations(WaveFixture(8, defenders));
        var map = basis.Military!;
        var field = map.Formations[0] with { Combat = new(15, 10, 10, 10, 10) };
        return basis with
        {
            Officers = basis.Officers.Select(p => p with { State = p.State with { LearnedTactics = [7000, 7001] } }).ToArray(),
            Military = map with
            {
                TerrainIds = Enumerable.Range(0, 60).Select(i => i % 20 >= 6 && i % 20 <= waterEnd ? 1 : 0).ToImmutableArray(),
                Terrains = [new(0, 1, null), new(1, null, 1) { IsWater = true }],
                Formations = map.Formations.SetItem(0, field)
                    .Add(field with { Id = 600, MovementBudget = 20, Combat = new(9, 9, 10, 7, 10) })
                    .Add(field with { Id = 650, Combat = new(13, 10, 10, 12, 10), Tactics = new(50, 100, [2], []) })
                    .Add(field with { Id = 700, MovementBudget = towerSpeed, Combat = new(10, 40, 10, 7, 10), Tactics = new(50, 100, [2], []) })
                    .Add(field with { Id = 750, MovementBudget = towerSpeed, Combat = new(10, 10, 40, 8, 10) }),
                Tactics = [new(7000, 6, TacticEffect.CounterTrap, 1, 1, 0, true, false, [400, 600, 650, 700, 750, 800, 801]),
                    new(7001, 2, TacticEffect.Martial, 20, 1, 0, true, true, [400, 600, 650, 700, 750, 800, 801])]
            },
            AiPolicy = basis.AiPolicy with { Military = basis.AiPolicy.Military with
                { Formations = basis.AiPolicy.Military.Formations
                    .SetItem(AiFormationRole.March, 600).Add(AiFormationRole.Mobile, 650)
                    .Add(AiFormationRole.SiegeTower, 700).Add(AiFormationRole.Ram, 750) } }
        };
    }

    [Theory]
    [InlineData(AiWork.Attack, 0, 700, 800, 7001)]
    [InlineData(AiWork.Attack, 6, 700, 801, 7001)]
    [InlineData(AiWork.Attack, 10, 700, 801, 7001)]
    [InlineData(AiWork.Attack, 13, 600, 801, 7001)]
    [InlineData(AiWork.FulfillRequest, 10, 700, 801, 7001)]
    public void WaterAtContactChangesTheLandRoleWithoutForcingACounter(AiWork work,
        int waterEnd, int land, int ship, int tactic)
    {
        var h = new Harness(WithFormationRequest(AssaultFixture(waterEnd), work), w => WithFormationRequest(w, work));
        Assert.Equal(1, h.Run(work, 1).Submitted);
        var order = h.SingleDeployment();
        Assert.Equal(land, order.FormationId);
        Assert.Equal(ship, order.NavalFormationId);
        Assert.Equal(tactic, order.Tactics[order.OfficerIds[0]]);
    }

    [Theory]
    [InlineData(399)]
    [InlineData(601)]
    public void AMinorFormationCannotCapTheInitialAssaultByItsId(int id)
    {
        var basis = Fixture(4);
        var map = basis.Military!;
        var h = new Harness(basis with { Military = map with
            { Formations = map.Formations.Add(map.Formations[0] with { Id = id, SoldierCapacity = 5000 }) } });
        Assert.Equal(1, h.Run(AiWork.Attack, 1).Submitted);
        Assert.Equal(400, h.SingleDeployment().FormationId);
    }

    [Theory]
    [InlineData(13, 65, false, 800)]
    [InlineData(13, 50, true, 801)]
    [InlineData(6, 50, true, 800)]
    [InlineData(6, 65, true, 801)]
    public void ShipSelectionDistinguishesCrossingFromFighting(int waterEnd, int speed, bool armed, int expected)
    {
        var basis = AssaultFixture(waterEnd);
        var map = basis.Military!;
        var h = new Harness(basis with { Military = map with { Formations = map.Formations.Select(f => f.Id switch
        {
            800 => f with { MovementBudget = 60, Combat = new(10, 10, 10, 10, 10) },
            801 => f with { MovementBudget = speed, Attack = armed ? f.Attack : null, Combat = new(20, 40, 20, 20, 10) },
            _ => f
        }).ToImmutableArray() } });
        Assert.Equal(1, h.Run(AiWork.Attack, 1).Submitted);
        Assert.Equal(expected, h.SingleDeployment().NavalFormationId);
    }

    [Theory]
    [InlineData(12, 801)]
    [InlineData(11, 800)]
    public void AnAssaultShipMustReachTheNearShore(int waterEnd, int expected)
    {
        var basis = AssaultFixture(waterEnd);
        var map = basis.Military!;
        var h = new Harness(basis with { Military = map with
        {
            Places = map.Places.Select(p => p.Id == 2 ? p with { Footprint = new(5, 5) } : p).ToImmutableArray(),
            TerrainIds = map.TerrainIds.Select((id, i) => i % 20 >= 14 ? 1 : id).ToImmutableArray(),
            Formations = map.Formations.Select(f => f.Id switch
            {
                800 => f with { Footprint = new(3, 3), Attack = new(10, true), Combat = new(10, 10, 10, 10, 10) },
                801 => f with { Footprint = new(3, 3), Attack = new(5, true) { RequiresWaterContact = true }, Combat = new(10, 50, 10, 10, 10) },
                _ => f
            }).ToImmutableArray()
        } });
        Assert.Equal(1, h.Run(AiWork.Attack, 1).Submitted);
        var order = h.SingleDeployment();
        Assert.Equal(600, order.FormationId);
        Assert.Equal(expected, order.NavalFormationId);
    }

    [Theory]
    [InlineData(16, true, 650)]
    [InlineData(15, false, 650)]
    [InlineData(14, false, 700)]
    [InlineData(14, true, 700)]
    public void AnExistingTowerUsesItsCurrentOrProjectedContactTerrain(int shore, bool engaged, int expected)
    {
        var basis = AssaultFixture(0, defenders: 20000);
        var map = basis.Military!;
        var h = new Harness(basis with { Military = map with
        {
            TerrainIds = map.TerrainIds.Select((id, i) => i % 20 >= shore ? 1 : id).ToImmutableArray(),
            Formations = map.Formations.Select(f => f.Id == 801
                ? f with { Attack = new(12, true) } : f).ToImmutableArray()
        } }, w => MilitaryScenario.WithUnits(w, MilitaryScenario.Column(900, 8, 77, 20000,
            new(MilitaryOrderKind.AttackSettlement, null, 2)) with
            { FormationId = 700, NavalFormationId = 801, HasEnteredDailyCycle = true, ContactTarget = engaged ? new(2, true) : null }));
        Assert.Equal(1, h.Run(AiWork.Attack, 1).Submitted);
        var order = h.SingleDeployment();
        Assert.Equal(expected, order.FormationId);
        Assert.Equal(expected == 650, order.Policies.AttackApproachingEnemies);
    }

    [Fact]
    public void ABasicBoatDoesNotLimitTheCrossingWhenALargerShipIsAvailable()
    {
        var basis = AssaultFixture(6);
        var map = basis.Military!;
        var h = new Harness(basis with { Military = map with
            { Formations = map.Formations.Select(f => f.Id == 800 ? f with { SoldierCapacity = 5000 } : f).ToImmutableArray() } });
        Assert.Equal(1, h.Run(AiWork.Attack, 1).Submitted);
        Assert.Equal(801, h.SingleDeployment().NavalFormationId);
    }

    [Theory]
    [InlineData(10, 750, 20000)]
    [InlineData(20, 750, 20000)]
    [InlineData(100, 700, 30000)]
    [InlineData(199, 700, 30000)]
    [InlineData(200, 700, 30000)]
    public void AWeakWallFavorsBreachingAndReducesTheOpeningDemand(int durability, int formation, int expected)
    {
        var h = new Harness(AssaultFixture(6, defenders: 15000), w => w with
            { Settlements = w.Settlements.Select(s => s.Id == 2 ? s with { Durability = durability, MaxDurability = 500 } : s).ToArray() });
        h.Run(AiWork.Attack, 4);
        var columns = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.Equal(formation, columns[0].FormationId);
        Assert.Equal(expected, columns.Sum(c => (long)c.Soldiers));
    }

    [Theory]
    [InlineData(8, 0, 0)]
    [InlineData(6, 2, 2)]
    [InlineData(4, 5, 5)]
    [InlineData(2, 17, 9)]
    [InlineData(1, 42, 6)]
    public void AFieldEscortLeavesAheadOfTheSiegeTeamRendezvous(int towerSpeed, int plannedWait, int finalWait)
    {
        var h = new Harness(AssaultFixture(6, towerSpeed, 20000), w => w with
            { Settlements = w.Settlements.Select(s => s.Id == 2 ? s with { Durability = 500, MaxDurability = 500 } : s).ToArray() });
        Assert.Equal(plannedWait > 9 ? 1 : 2, h.Run(AiWork.Attack, 2).Submitted);
        if (plannedWait > 9)
        {
            var pending = Assert.Single(Assert.Single(h.Military.Campaigns).Pending);
            Assert.Equal(plannedWait, pending.DepartureDay - h.Engine.Clock.DayNumber);
            while (h.Engine.Clock.DayNumber < pending.DepartureDay && h.Commands.Count == 1)
            {
                var state = h.State.WithCampaigns(1, h.Military.Campaigns);
                h.Engine.EndControl(new("player"));
                h.Engine.EndControl(new("ai:2"));
                h.Engine.AdvanceXun();
                h.Military.Run(AiWork.Attack, 2, state, state.Corps[0], continuationOnly: true);
            }
        }
        var orders = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.Equal([700, 650], orders.Select(c => c.FormationId));
        Assert.Equal([0, finalWait], orders.Select(c => c.DepartureDelayDays));
        Assert.All(orders, c => Assert.Equal(801, c.NavalFormationId));
        Assert.Equal(new UnitPolicies(false, false, true, true), orders[0].Policies);
        Assert.Equal(new UnitPolicies(true, false, true, true), orders[1].Policies);
        Assert.Equal(orders[0].Order, orders[1].Order);
    }

    [Fact]
    public void ExpensiveTowerLeavesNoShipBudgetSoTheFieldTeamStillCrosses()
    {
        var basis = AssaultFixture(6);
        var h = new Harness(basis with { Military = basis.Military! with
            { Formations = basis.Military.Formations.Select(f => f.Id == 700 ? f with { DeploymentCost = 99999 } : f).ToImmutableArray() } });
        Assert.Equal(1, h.Run(AiWork.Attack, 1).Submitted);
        var command = h.SingleDeployment();
        Assert.Equal(650, command.FormationId);
        Assert.Equal(801, command.NavalFormationId);
        Assert.False(command.Policies.AttackApproachingEnemies);
    }

    private static ScenarioInitialState StagingFixture(int speed = 1)
    {
        var basis = AssaultFixture(0, speed, 16000);
        var map = basis.Military!;
        return basis with
        {
            Settlements = [basis.Settlements[0], basis.Settlements[1] with { Durability = 500, MaxDurability = 500 },
                basis.Settlements[0] with { Id = 3, X = 10, Kind = SettlementKind.Facility, Soldiers = 0, Morale = 0 }],
            RegionCityIds = new(basis.RegionCityIds) { [3] = 1 },
            RegionNameKeys = new(basis.RegionNameKeys) { [3] = "port" },
            Military = map with
            {
                Places = map.Places.Add(map.Places[0] with { Id = 3, Position = new(52, 7), FacilityTypeId = 700 }),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 < 8 ? 1 : i % 20 < 12 ? 3 : 2)).ToImmutableArray()
            }
        };
    }

    [Theory]
    [InlineData(57, 29, 15, true)]  // A training turn still leaves 82 morale against 71 on the direct march.
    [InlineData(49, 29, 15, false)] // The same detour now misses the direct attack.
    [InlineData(50, 19, 20, false)] // A late arrival also misses training and loses a whole turn.
    [InlineData(51, 19, 20, true)]  // The direct column also loses two days in that comparison.
    [InlineData(40, 7, 20, true)]   // A full turn saved without training.
    [InlineData(30, 8, 20, false)]  // Waiting for orders consumes the small marching gain.
    public void BothApproachesPayForExposedMarching(int direct, int first, int last, bool expected)
    {
        var port = new Harness(StagingFixture()).Engine.Snapshot.Settlements.Single(s => s.Id == 3);
        Assert.Equal(expected, ForwardPlanner.WorthStaging(100, 36850, port, direct, first, last));
    }

    [Theory]
    [InlineData(16000, 30000, 2)]
    [InlineData(5000, 10000, 1)]
    public void StagingChecksEngineCapacityAgainstThePlannedColumn(uint defenders, uint ramCapacity, int columns)
    {
        var basis = StagingFixture();
        var map = basis.Military!;
        var h = new Harness(basis with { Military = map with { Formations = map.Formations.Select(f => f.Id switch
        {
            700 => f with { SoldierCapacity = 10000 },
            750 => f with { SoldierCapacity = ramCapacity, Combat = new(10, 39, 10, 7, 10) },
            _ => f
        }).ToImmutableArray() } }, w => w with
            { Settlements = w.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = defenders } : s).ToArray() });
        Assert.Equal(columns, h.Run(AiWork.Attack, 2).Submitted);
        Assert.All(h.Commands.Cast<DeployUnitCommand>(), c => Assert.Equal(MilitaryOrderKind.Return, c.Order.Kind));
    }

    [Theory]
    [InlineData(1, 12000u, 16000u, 2)]
    [InlineData(2, 12000u, 16000u, 1)]
    [InlineData(2, 5000u, 26000u, 2)]
    public void StagingOnlyImportsTheGapAfterAReadyLocalColumn(int residents, uint soldiers, uint defenders, int expected)
    {
        var basis = StagingFixture();
        var h = new Harness(basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 3 ? s with { Soldiers = soldiers, Morale = 100 } :
                s.Id == 2 ? s with { Soldiers = defenders } : s).ToArray(),
            Officers = basis.Officers.Select(o => o.State.OwnerId == 1 && o.State.Id > 8 - residents
                ? o with { State = o.State with { SettlementId = 3 } } : o).ToArray()
        });
        h.Run(AiWork.Attack, 2);
        var moves = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.All(moves, c => Assert.Equal(new MilitaryOrder(MilitaryOrderKind.Return, null, 3), c.Order));
        Assert.Equal(expected, moves.Length);
        var plan = Assert.Single(h.Military.Campaigns);
        Assert.Equal(3, plan.Preparation!.RequiredStaff);
        Assert.Equal(soldiers + moves.Sum(c => (long)c.Soldiers), plan.Preparation.RequiredGarrison);
        var state = h.State.WithCampaigns(1, [plan]);
        h.Engine.EndControl(new("player"));
        h.Engine.EndControl(new("ai:2"));
        h.Engine.AdvanceXun();
        h.Commands.Clear();
        h.Military.Run(AiWork.Attack, 2, state, state.Corps[0]);
        Assert.Contains(h.Commands, c => c is DeployUnitCommand { SettlementId: 3,
            Order: { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: 2 } });
    }

    [Fact]
    public void FastApproachStationsTheWholeWaveBeforePlanningANewAssault()
    {
        var h = new Harness(StagingFixture());
        Assert.Equal(2, h.Run(AiWork.Attack, 2).Submitted);
        var stationed = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.All(stationed, c =>
        {
            Assert.Equal(600, c.FormationId);
            Assert.Equal(MilitaryOrderKind.Return, c.Order.Kind);
            Assert.Equal(3, c.Order.SettlementId);
            Assert.False(c.ConfirmAttack);
        });
        h.Engine.EndControl(new("player"));
        h.Engine.EndControl(new("ai:2"));
        var after = h.Engine.AdvanceXun().Snapshot;
        Assert.Equal(stationed.Sum(c => (long)c.Soldiers), after.Settlements.Single(s => s.Id == 3).Soldiers);
        Assert.All(stationed.SelectMany(c => c.OfficerIds), id => Assert.Equal(3, after.Officers.Single(p => p.Id == id).SettlementId));
        h.Commands.Clear();
        Assert.True(h.Run(AiWork.Attack, 2).Submitted > 0);
        Assert.Contains(h.Commands, c => c is DeployUnitCommand
            { SettlementId: 3, FormationId: 700, Order: { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: 2 } });
    }

    [Theory]
    [InlineData("short")]
    [InlineData("full")]
    [InlineData("pressure")]
    [InlineData("reinforcement")]
    [InlineData("crossCorps")]
    [InlineData("marchCapacity")]
    public void ACompromisedStopKeepsTheDirectAttack(string reason)
    {
        var basis = StagingFixture(reason == "short" ? 4 : 1);
        if (reason == "marchCapacity")
            basis = basis with { Military = basis.Military! with
                { Formations = basis.Military.Formations.Select(f => f.Id == 600 ? f with { SoldierCapacity = 1000 } : f).ToImmutableArray() } };
        if (reason == "crossCorps")
            basis = basis with
            {
                Settlements = basis.Settlements.Select(s => s.Id == 3 ? s with { CorpsId = 3 } : s).ToArray(),
                Officers = basis.Officers.Select(o => o.State.Id == 8 ? o with
                    { State = o.State with { SettlementId = 3, Status = OfficerStatus.Governor } } : o).ToArray(),
                Information = basis.Information with { Corps = [.. basis.Information.Corps, new(3, 1, 8, new(3000, 3000))] }
            };
        var h = new Harness(basis, w => w with
        {
            Settlements = w.Settlements.Select(s => s.Id == 3 && reason == "full" ? s with { SoldierCapacity = 25000 } : s).ToArray(),
            Units = reason is "pressure" or "reinforcement"
                ? [new(900, reason == "pressure" ? 2 : 1, new(56, 7), 1000)
                    { ServicePlaceId = reason == "pressure" ? 2 : 1, FormationId = 400, NavalFormationId = 800,
                        Order = new(MilitaryOrderKind.AttackSettlement, null, reason == "pressure" ? 3 : 2) }] : [],
            Simulation = w.Simulation with { NextUnitId = 901 }
        });
        Assert.True(h.Run(AiWork.Attack, 2).Submitted > 0);
        Assert.All(h.Commands.Cast<DeployUnitCommand>(), c => Assert.Equal(MilitaryOrderKind.AttackSettlement, c.Order.Kind));
    }

    private static ScenarioInitialState TwoDirections(int secondX)
    {
        var basis = StagingFixture();
        var map = basis.Military!;
        return basis with
        {
            Settlements = [basis.Settlements[0] with { Soldiers = 22000 }, .. basis.Settlements.Skip(1),
                basis.Settlements[0] with { Id = 4, Soldiers = 22000, X = secondX, Y = 2 }],
            Officers = basis.Officers.Select(o => o.State.Id is >= 5 and <= 8
                ? o with { State = o.State with { SettlementId = 4 } } : o).ToArray(),
            RegionCityIds = new(basis.RegionCityIds) { [4] = 4 },
            RegionNameKeys = new(basis.RegionNameKeys) { [4] = "support" },
            Military = map with
            {
                Places = map.Places.Add(map.Places[0] with { Id = 4, Position = new(secondX * 5 + 2, 12) }),
                RegionIds = map.RegionIds.Select((id, i) => i / 20 == 2 && Math.Abs(i % 20 - secondX) <= 1 ? 4 : id)
                    .ToImmutableArray()
            }
        };
    }

    [Theory]
    [InlineData(3, 2)]
    [InlineData(16, 1)]
    [InlineData(17, 1)]
    public void OnlyTheDistantColumnsEnterTheForwardPost(int secondX, int staged)
    {
        var content = TwoDirections(secondX);
        var h = new Harness(content);
        Assert.Equal(staged, h.Run(AiWork.Attack, 2).Submitted);
        var moves = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.All(moves, m => Assert.Equal(MilitaryOrderKind.Return, m.Order.Kind));
        Assert.All(moves, m => Assert.Equal(3, m.Order.SettlementId));
        Assert.Equal(staged, moves.Select(m => m.SettlementId).Distinct().Count());
        Assert.Contains(moves, m => m.SettlementId == 1);
        var campaign = Assert.Single(h.Military.Campaigns);
        Assert.Equal(3, campaign.BaseId);
        Assert.Equal(2, campaign.ObjectiveId);
        Assert.Equal(moves.Sum(m => (long)m.Soldiers), campaign.Preparation!.RequiredGarrison);
        Assert.Equal(staged + 1, campaign.Preparation.RequiredStaff);
        Assert.Equal(0u, campaign.Preparation.RecruitUntil);
        var state = h.State.WithCampaigns(1, [campaign]);
        h.Engine.EndControl(new("player"));
        h.Engine.EndControl(new("ai:2"));
        h.Engine.AdvanceXun();
        h.Commands.Clear();
        h.Military.Run(AiWork.Attack, 2, state, state.Corps[0]);
        var attacks = h.Commands.OfType<DeployUnitCommand>().ToArray();
        Assert.Contains(attacks, a => a.SettlementId == 3 && a.Order.Kind == MilitaryOrderKind.AttackSettlement);
        if (staged == 1)
        {
            // The nearby escort now fits in the current order window.
            var escort = Assert.Single(attacks, a => a.SettlementId == 4);
            Assert.True(escort.Policies.AttackApproachingEnemies);
            Assert.Equal(2, escort.Order.SettlementId);
            var snapshot = h.Engine.Snapshot;
            var forecast = new MilitaryArrivalForecast(snapshot, new(content.Military!));
            int? Arrival(int home) => forecast.Estimate(snapshot.Units.Single(u => u.ServicePlaceId == home).Id).Days;
            Assert.Equal(3, Arrival(3) - Arrival(4));
            Assert.Empty(Assert.Single(h.Military.Campaigns).Pending);
        }
    }

    [Fact]
    public void AStrongNearbyCityNeedNotWaitForDistantHelp()
    {
        var basis = TwoDirections(16);
        var h = new Harness(basis with { Settlements = basis.Settlements.Select(s => s.Id == 4
            ? s with { Soldiers = 60000 } : s).ToArray() });
        Assert.True(h.Run(AiWork.Attack, 2).Submitted > 0);
        Assert.All(h.Commands.Cast<DeployUnitCommand>(), m =>
        {
            Assert.Equal(4, m.SettlementId);
            Assert.Equal(MilitaryOrderKind.AttackSettlement, m.Order.Kind);
        });
    }

    [Theory]
    [InlineData(1, 4)]
    [InlineData(25, 3)]
    public void TheTotalTravelTimeDecidesBetweenTwoForwardPosts(int crossing, int expected)
    {
        var basis = StagingFixture();
        var map = basis.Military!;
        var h = new Harness(basis with
        {
            Settlements = [.. basis.Settlements.Take(2), basis.Settlements[2] with { X = 8 },
                basis.Settlements[2] with { Id = 4, X = 13, Y = 5 }],
            RegionCityIds = new(basis.RegionCityIds) { [4] = 1 },
            RegionNameKeys = new(basis.RegionNameKeys) { [4] = "second" },
            Military = map with
            {
                Height = 7,
                Places = map.Places.SetItem(2, map.Places[2] with { Position = new(42, 7) })
                    .Add(map.Places[2] with { Id = 4, Position = new(67, 27) }),
                RegionIds = Enumerable.Range(0, 140).Select(i =>
                    (int?)(i % 20 < 8 ? 1 : i / 20 >= 2 ? 4 : i % 20 < 12 ? 3 : 2)).ToImmutableArray(),
                Terrains = [.. map.Terrains, new(2, crossing, null)],
                TerrainIds = Enumerable.Range(0, 140).Select(i => i / 20 == 3 ? 2 : 0).ToImmutableArray()
            }
        });
        Assert.Equal(2, h.Run(AiWork.Attack, 2).Submitted);
        Assert.All(h.Commands.Cast<DeployUnitCommand>(), m => Assert.Equal(expected, m.Order.SettlementId));
    }

    [Theory]
    [InlineData(10, 3)]
    [InlineData(7, 3)] // The alternative takes 11 days in its siege formation, not the surveyed two.
    [InlineData(6, 4)]
    public void ForwardArrivalIsPricedBeforeChoosingTheObjective(int stopX, int expected)
    {
        var basis = StagingFixture();
        var map = basis.Military!;
        var h = new Harness(basis with
        {
            Settlements = [basis.Settlements[0], basis.Settlements[1] with { DraftPopulation = 150000 },
                basis.Settlements[2] with { X = stopX }, basis.Settlements[1] with { Id = 4, X = 3, Y = 2, DraftPopulation = 0 }],
            RegionCityIds = new(basis.RegionCityIds) { [4] = 4 },
            RegionNameKeys = new(basis.RegionNameKeys) { [4] = "other" },
            Military = map with
            {
                Places = map.Places.SetItem(2, map.Places[2] with { Position = new(stopX * 5 + 2, 7) })
                    .Add(map.Places[1] with { Id = 4, Position = new(17, 12) }),
                RegionIds = map.RegionIds.SetItem(43, 4).SetItem(27, 3)
            }
        });
        Assert.True(h.Run(AiWork.Attack, 2).Submitted > 0);
        Assert.Equal(expected, Assert.IsType<DeployUnitCommand>(h.Commands.First()).Order.SettlementId);
    }

    [Theory]
    [InlineData(3, 90000u, 10000u)]
    [InlineData(16, 22000u, 22000u)]
    public void ARearCityCanStageEvenOutsideTheDirectAttackRange(int secondX, uint rear, uint nearby)
    {
        var basis = TwoDirections(secondX);
        var map = basis.Military!;
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id switch
            {
                1 => s with { Soldiers = rear },
                4 => s with { Soldiers = nearby },
                _ => s
            }).ToArray(),
            Military = map with
            {
                Terrains = [.. map.Terrains, new(2, 82, null)],
                TerrainIds = map.TerrainIds.Select((id, i) => i % 20 == 6 ? 2 : id).ToImmutableArray()
            }
        };
        var h = new Harness(content);
        Assert.True(h.Run(AiWork.Attack, 2).Submitted > 0);
        Assert.All(h.Commands, c => Assert.True(c is DeployUnitCommand
            { SettlementId: 1, Order: { Kind: MilitaryOrderKind.Return, SettlementId: 3 } }));
    }
}
