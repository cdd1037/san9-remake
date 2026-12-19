using System.Collections.Immutable;
using San9.Application.AI.Planning;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Application.Tests.AI.Military;

public sealed partial class MilitaryPlannerTests
{
    private static ScenarioInitialState WaveFixture(int people, uint defenders, int personality = 0, bool aggressive = false)
    {
        var basis = Fixture(people);
        return basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = defenders } : s).ToArray(),
            Officers = basis.Officers.Select(o => o.State.Id == 1
                ? o with { State = o.State with { Personality = personality } } : o).ToArray(),
            AiPolicy = basis.AiPolicy with { Military = basis.AiPolicy.Military with
                { AggressiveRulerIds = aggressive ? [1] : [] } }
        };
    }

    [Theory]
    [InlineData(10000, 20, 1, 20000)]
    [InlineData(60000, 20, 8, 90000)]
    [InlineData(120000, 5, 0, 0)]
    [InlineData(120000, 6, 0, 0)]
    [InlineData(120000, 7, 7, 80000)]
    [InlineData(120000, 20, 17, 180000)]
    public void OrdinaryWavesScaleWithDemandAndRemainingOrders(int defenders, int orders, int teams, int soldiers)
    {
        var basis = WaveFixture(24, (uint)defenders);
        var h = new Harness(basis with
        {
            Settlements = basis.Settlements.Select(s => s with
                { Soldiers = s.Id == 1 ? 200000u : s.Soldiers, SoldierCapacity = 300000 }).ToArray()
        });
        var attack = h.Run(AiWork.Attack, orders);
        Assert.Equal(teams, attack.Submitted);
        var columns = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.Equal(soldiers, columns.Sum(c => (long)c.Soldiers));
        var people = columns.SelectMany(c => c.OfficerIds).ToArray();
        Assert.Equal(people.Length, people.Distinct().Count());
        Assert.True(people.Length < 24);
        if (teams >= 8)
        {
            Assert.Equal(23, people.Length);
            Assert.Equal(Enumerable.Range(1, teams), columns.Select(c => c.OfficerIds[0]));
            Assert.True(columns.Max(c => c.OfficerIds.Length) - columns.Min(c => c.OfficerIds.Length) <= 1);
        }
    }

    [Fact]
    public void AFormationLimitAppliesToEachCommanderBeforeCountingTheNextColumn()
    {
        var basis = WaveFixture(12, 60000);
        var h = new Harness(basis with
        {
            Military = basis.Military! with { Formations = basis.Military.Formations
                .Select(f => f with { SoldierCapacity = 10000 }).ToImmutableArray() }
        });
        Assert.Equal(8, h.Run(AiWork.Attack).Submitted);
        Assert.All(h.Commands.Cast<DeployUnitCommand>(), c => Assert.Equal(10000u, c.Soldiers));
    }

    [Theory]
    [InlineData(40000u, 0, false, 0)]
    [InlineData(40000u, 3, true, 1)]
    [InlineData(25000u, 0, false, 1)]
    [InlineData(25000u, 3, false, 0)]
    public void TheRulerAndActualCommanderCapacityDetermineTheRiskOfASingleSortie(
        uint defenders, int personality, bool aggressive, int expected)
    {
        var h = new Harness(WaveFixture(2, defenders, personality, aggressive));
        var result = h.Run(AiWork.Attack);
        Assert.Equal(expected, result.Submitted);
        if (expected == 0)
        {
            Assert.Equal(0, result.PathSearches);
            Assert.Equal(0, result.Attempts);
            Assert.Empty(h.Commands);
        }
    }

    [Theory]
    // Three paid officers need 27 in the treasury until the next revenue.
    [InlineData(500u, 0)]
    [InlineData(600u, 0)]
    [InlineData(627u, 2)]
    [InlineData(900u, 2)]
    [InlineData(927u, 3)]
    public void TheWholeWaveReservesMoneyAndCommandersBeforeLaunching(uint money, int expected)
    {
        var basis = WaveFixture(4, 40000);
        var content = basis with
        {
            Military = basis.Military! with { Formations = basis.Military.Formations
                .Select(f => f.Id == 400 ? f with { DeploymentCost = 300 } : f).ToImmutableArray() },
            Information = basis.Information with { Corps = basis.Information.Corps.Select(c => c with
                { Treasury = new(money, 100000) }).ToArray() }
        };
        var h = new Harness(content);
        var before = h.Engine.Snapshot;
        Assert.Equal(expected, h.Run(AiWork.Attack).Submitted);
        if (expected == 0)
        {
            StateAssert.Equal(before, h.Engine.Snapshot);
            return;
        }
        var units = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.Equal(expected, units.Length);
        Assert.All(units, u => Assert.Single(u.OfficerIds));
        Assert.Equal(expected, units.SelectMany(u => u.OfficerIds).Distinct().Count());
        Assert.Equal(money - expected * 300, h.Engine.Snapshot.Corps.Single(c => c.Id == 1).Treasury.Money);
        Assert.Equal(90000 - units.Sum(u => (long)u.Soldiers), h.Engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers);
    }

    [Theory]
    [InlineData(true, 11, 2, 20000u, true)]
    [InlineData(false, 14, 1, 20000u, true)]
    [InlineData(true, 17, 1, 20000u, false)]
    [InlineData(true, 17, 1, 10000u, true)]
    public void ExtraTravelIsAnOpportunityCostInsteadOfAHardDeadline(bool facility, int x,
        int speed, uint defenders, bool expected)
    {
        var basis = WithNavalFormations(WaveFixture(2, defenders), slow: false, harbor: facility);
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 2 ? s with { X = x } : s).ToArray(),
            Military = basis.Military! with
            {
                Formations = basis.Military.Formations.Select(f => f with { MovementBudget = speed }).ToImmutableArray(),
                Places = basis.Military.Places.Select(p => p.Id == 2 ? p with { Position = new(5 * x + 2, 7) } : p).ToImmutableArray()
            }
        };
        var h = new Harness(content);
        var reference = new MilitaryRouteQueryContext(h.Engine.Snapshot, new(content.Military!));
        var days = reference.Estimate(new(901, 1, new(7, 7), 20000) { FormationId = 400, NavalFormationId = 800,
            Order = new(MilitaryOrderKind.AttackSettlement, null, 2) }, null).Days;
        Assert.True(days > (facility ? 24 : 60), days.ToString());
        Assert.Equal(expected ? 1 : 0, h.Run(AiWork.Attack).Submitted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NearbyFacilitiesCanFightAcrossAnUnbuiltRegionWithoutMilitaryLinks(bool interveningRegion)
    {
        var basis = Fixture(4);
        var content = basis with
        {
            Settlements = [basis.Settlements[0] with { Soldiers = 0, Morale = 0 }, basis.Settlements[1],
                basis.Settlements[0] with { Id = 3, X = 4, Soldiers = 190854, Kind = SettlementKind.Facility },
                basis.Settlements[1] with { Id = 4, X = 10, Soldiers = 9000, Kind = SettlementKind.Facility }],
            Officers = basis.Officers.Select(o => o.State.OwnerId == 1 ? o with
                { State = o.State with { SettlementId = 3 } } : o).ToArray(),
            RegionCityIds = new(basis.RegionCityIds) { [3] = 1, [4] = 2, [5] = 2 },
            RegionNameKeys = new(basis.RegionNameKeys) { [3] = "harbor", [4] = "fort", [5] = "gap" },
            UnbuiltPlaces = [new(5, new(37, 7))],
            Military = basis.Military! with
            {
                Places = basis.Military.Places.Add(new(3, new(22, 7), new(1, 1)) { Combat = basis.Military.Places[0].Combat })
                    .Add(new(4, new(52, 7), new(1, 1)) { Combat = basis.Military.Places[1].Combat }),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 < 3 ? 1 : i % 20 < 7 ? 3 :
                    i % 20 == 7 && interveningRegion ? 5 : i % 20 < 12 ? 4 : 2)).ToImmutableArray()
            }
        };
        var h = new Harness(content);
        var map = new StrategicGeography(content, new(content.Military!), h.Engine.Snapshot);
        Assert.Equal(!interveningRegion, map.Borders(3, 4));
        var report = h.Run(AiWork.Attack, 1);
        Assert.Equal(1, report.Submitted);
        var command = Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(3, command.SettlementId);
        Assert.Equal(4, command.Order.SettlementId);
    }

    [Theory]
    [InlineData("timely", 1)]
    [InlineData("waypoint", 1)]
    [InlineData("delayed", 0)]
    [InlineData("late", 0)]
    [InlineData("enough", 0)]
    public void OnlyTimelyTroopsCanCompleteAWaveAndAFullyCoveredTargetNeedsNoMore(string scenario, int expected)
    {
        var basis = WaveFixture(2, 40000);
        var content = basis with { Military = basis.Military! with
            { Formations = basis.Military.Formations.Add(basis.Military.Formations[0] with
                { Id = 600, MovementBudget = 1, SoldierCapacity = 100000 }) } };
        var h = new Harness(content, w => w with
        {
            Units = [new(901, 1, new(scenario == "late" ? 12 : 57, 7), scenario == "enough" ? 80000u : 10000u)
            {
                FormationId = scenario is "late" or "delayed" or "enough" ? 600 : 400, Morale = 100,
                ServicePlaceId = 1, Waypoint = scenario == "waypoint" ? new(42, 7) : null,
                DepartureDaysRemaining = scenario == "delayed" ? 9 : 0,
                Order = new(MilitaryOrderKind.AttackSettlement, null, 2)
            }],
            Simulation = w.Simulation with { NextUnitId = 902 }
        });
        Assert.Equal(expected, h.Run(AiWork.Attack).Submitted);
    }

    [Theory]
    [InlineData(20, 37, 1)]
    [InlineData(2, 37, 0)]
    [InlineData(2, 17, 0)]
    public void EnemyReinforcementsUseTheSameArrivalWindowAsTheOpening(int speed, int convoyX, int expected)
    {
        var basis = WaveFixture(2, 10000);
        var content = basis with { Military = basis.Military! with { Formations = basis.Military.Formations
            .Select(f => f with { MovementBudget = f.Id == 400 ? speed : 2 }).ToImmutableArray() } };
        var h = new Harness(content, w => w with
        {
            Units = [new(901, 2, new(convoyX, 2), 30000)
            {
                FormationId = 500, ServicePlaceId = 2, Morale = 90,
                Order = new(MilitaryOrderKind.Transport, null, 2)
            }],
            Simulation = w.Simulation with { NextUnitId = 902 }
        });
        var rescue = new MilitaryArrivalForecast(h.Engine.Snapshot, new(content.Military!)).Estimate(901);
        Assert.Equal(ArrivalEstimateStatus.Known, rescue.Status);
        Assert.Equal(convoyX == 17, rescue.Days > 20);
        Assert.Equal(expected, h.Run(AiWork.Attack, 1).Submitted);
        if (expected == 0) return;
        var attack = h.Engine.Snapshot.Units.Single(u => u.OwnerId == 1);
        var arrival = new MilitaryArrivalForecast(h.Engine.Snapshot, new(content.Military!)).Estimate(attack.Id);
        Assert.True(arrival.Days + 10 < rescue.Days);
    }

    [Theory]
    [InlineData(0, 3, 1)]
    [InlineData(3, 0, 0)]
    public void ADelegatedCorpsUsesItsGovernorForRiskAndCannotBorrowTheRulersArmy(
        int governor, int ruler, int expected)
    {
        var basis = SupportReliefFixture(4);
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 3 ? s with { Soldiers = 40000, CorpsId = 3 }
                : s.Id == 2 ? s with { Soldiers = 15000 } : s).ToArray(),
            Officers = basis.Officers.Select(o => o.State.Id switch
            {
                1 => o with { State = o.State with { Personality = ruler } },
                2 => o with { State = o.State with { Status = OfficerStatus.Governor, SettlementId = 3, Personality = governor } },
                3 or 4 => o with { State = o.State with { SettlementId = 3 } },
                _ => o
            }).ToArray(),
            Information = basis.Information with { Corps = [.. basis.Information.Corps, new(3, 1, 2, new(3000, 3000))] }
        };
        var h = new Harness(content, automaticContext: true, corpsId: 3);
        Assert.Equal(expected, h.Run(AiWork.Attack, 1).Submitted);
        Assert.All(h.Commands.Cast<DeployUnitCommand>(), command =>
        {
            Assert.Equal(3, command.SettlementId);
            Assert.Equal(10000u, command.Soldiers);
            Assert.DoesNotContain(1, command.OfficerIds);
        });
    }

    private static ScenarioInitialState TwoOrigins(int movement, uint defenders = 40000, bool nearLeader = false)
    {
        var basis = SupportReliefFixture(4);
        return basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 3 ? s with { Soldiers = 30000 }
                : s.Id == 2 ? s with { Soldiers = defenders } : s).ToArray(),
            Officers = basis.Officers.Select(o => o.State.Id == 4 || o.State.Id == (nearLeader ? 1 : 3)
                ? o with { State = o.State with { SettlementId = 3 } } : o).ToArray(),
            Military = basis.Military! with { Formations = basis.Military.Formations.Select(f =>
                f with { MovementBudget = movement }).ToImmutableArray() }
        };
    }

    [Theory]
    // The nearby column needs 14 days to arrive and ten days of provisions after arrival.
    [InlineData(6240, 1)]
    [InlineData(6239, 0)]
    public void AColumnDoesNotWaitForAnUnaffordablePartner(uint food, int expected)
    {
        var content = TwoOrigins(3, 23000, nearLeader: true);
        var both = new Harness(content);
        Assert.Equal(2, both.Run(AiWork.Attack).Submitted);
        Assert.True(both.Engine.Snapshot.Units.Single(u => u.ServicePlaceId == 3).DepartureDaysRemaining > 0);

        var h = new Harness(content, w => w with
        {
            Corps = w.Corps.Select(c => c with { Treasury = new(100000, food) }).ToArray()
        });
        Assert.Equal(expected, h.Run(AiWork.Attack).Submitted);
        if (expected == 0) return;
        var single = Assert.Single(h.Engine.Snapshot.Units);
        Assert.Equal(3, single.ServicePlaceId);
        Assert.Equal(0, single.DepartureDaysRemaining);
    }

    [Theory]
    [InlineData(3, 2)]
    [InlineData(1, 0)]
    public void TwoOriginsWaitForOneAnotherOrDeclineAnUnsupportedWave(int movement, int expected)
    {
        var content = TwoOrigins(movement);
        var h = new Harness(content);
        Assert.Equal(expected, h.Run(AiWork.Attack).Submitted);
        if (expected == 0) return;
        var after = h.Engine.Snapshot;
        var near = after.Units.Single(u => u.ServicePlaceId == 3);
        var far = after.Units.Single(u => u.ServicePlaceId == 1);
        Assert.Equal(0, far.DepartureDaysRemaining);
        Assert.InRange(near.DepartureDaysRemaining, 1, 9);
        var forecast = new MilitaryArrivalForecast(after, new(content.Military!));
        var first = forecast.Estimate(near.Id);
        var second = forecast.Estimate(far.Id);
        Assert.Equal(ArrivalEstimateStatus.Known, first.Status);
        Assert.Equal(ArrivalEstimateStatus.Known, second.Status);
        Assert.InRange(Math.Abs(first.Days!.Value - second.Days!.Value), 0, 1);
    }
}
