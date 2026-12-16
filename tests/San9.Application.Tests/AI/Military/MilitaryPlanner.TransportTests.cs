using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests.AI.Military;

public sealed partial class MilitaryPlannerTests
{
    private static ScenarioInitialState Logistics(uint garrison, bool forwardDonor = false)
    {
        var basis = SplitTransportFixture();
        return basis with
        {
            Settlements = [.. basis.Settlements.Select(s => s.Id switch
                {
                    1 => s with { Soldiers = garrison },
                    2 => s with { Soldiers = 40000 },
                    3 => s with { Soldiers = 80000 },
                    _ => s
                }), basis.Settlements[2] with { Id = 4, X = 5, Soldiers = forwardDonor ? 0u : 50000u, Morale = forwardDonor ? 0 : 100 }],
            Officers = basis.Officers.Select(p => p.State.OwnerId != 1 || p.State.Id == 1 ? p :
                p with { State = p.State with { SettlementId = p.State.Id <= 6 ? 3 : 4 } }).ToArray(),
            RegionCityIds = new(basis.RegionCityIds) { [4] = 4 },
            RegionNameKeys = new(basis.RegionNameKeys) { [4] = "second-rear" },
            CityConnections = [.. basis.CityConnections, new(4, 1), new(1, 3)],
            Military = basis.Military! with
            {
                Places = basis.Military.Places.Add(new(4, new(27, 7), new(1, 1))),
                RegionIds = basis.Military.RegionIds.Select((id, i) =>
                    forwardDonor && i == 3 ? 2 : i % 20 == 5 ? 4 : id).ToImmutableArray()
            }
        };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConvoysFillAnUnderfundedFrontAndOnlyChargeAcceptedLoads(bool refuseFirst)
    {
        var h = new Harness(Logistics(25000), rejectCommand: c =>
            refuseFirst && c is TransportUnitCommand { SettlementId: 3 });
        var result = h.Run(AiWork.Transport);
        Assert.Equal(refuseFirst ? 1 : 2, result.Submitted);
        Assert.Equal(refuseFirst ? 1 : 0, result.Rejected);
        var commands = h.Commands.Cast<TransportUnitCommand>().ToArray();
        Assert.Equal(new[] { 3, 4 }, commands.Select(c => c.SettlementId));
        Assert.Equal(new[] { 10000u, refuseFirst ? 10000u : 5000u }, commands.Select(c => c.Soldiers));
        Assert.All(commands, c => { Assert.Equal(1, c.DestinationId); Assert.True(c.StationOfficers); });
        Assert.Equal(refuseFirst ? 10000L : 15000L, h.Engine.Snapshot.Units.Sum(u => (long)u.Soldiers));
        Assert.Equal(refuseFirst ? 80000u : 70000u, h.Engine.Snapshot.Settlements.Single(s => s.Id == 3).Soldiers);
        if (!refuseFirst) Assert.Equal(0, h.Run(AiWork.Transport).Submitted);
    }

    [Theory]
    [InlineData(25000u, 80000u, false, 10000u)]
    [InlineData(25000u, 54000u, false, 4000u)]
    [InlineData(25000u, 48000u, false, 0u)]
    [InlineData(25000u, 80000u, true, 0u)]
    [InlineData(90000u, 150000u, false, 0u)]
    public void OnlyASafeFrontSendsLocalSurplusForARealShortage(uint receiver, uint donor, bool pressured, uint expected)
    {
        var h = new Harness(Logistics(receiver, forwardDonor: true), w =>
        {
            var world = pressured ? EnemyArmy(w, target: 3) : w;
            return world with { Settlements = world.Settlements.Select(s => s.Id == 3 ? s with { Soldiers = donor } : s).ToArray() };
        });
        var result = h.Run(AiWork.Transport);
        Assert.Equal(expected > 0 ? 1 : 0, result.Submitted);
        Assert.Equal(donor - expected, h.Engine.Snapshot.Settlements.Single(s => s.Id == 3).Soldiers);
        if (expected == 0) return;
        var command = Assert.IsType<TransportUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(1, command.DestinationId);
        Assert.Equal(expected, command.Soldiers);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void ConvoyOfficersStayOnlyWhenBothPostsCanAffordIt(bool incomingStays, bool shortStaff, bool expected)
    {
        var h = new Harness(Logistics(19000), w => w with
        {
            Officers = w.Officers.Select(p => p.Id == 12 ? p with { SettlementId = null, UnitId = 900 }
                : p.Id == 11 ? p with { SettlementId = 1 }
                : shortStaff && p.Id is >= 4 and <= 6 ? p with { SettlementId = 4 } : p).ToArray(),
            Units = [new(900, 1, new(32, 7), 10000)
            {
                FormationId = 500, CommanderId = 12, Morale = 90, CorpsId = 1, ServicePlaceId = 4,
                Order = new(MilitaryOrderKind.Transport, null, 1) { StationOfficers = incomingStays }
            }],
            Simulation = w.Simulation with { NextUnitId = 901 }
        });
        Assert.Equal(1, h.Run(AiWork.Transport, 1).Submitted);
        var command = Assert.IsType<TransportUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(3, command.SettlementId);
        Assert.Equal(expected, command.StationOfficers);
    }

    [Theory]
    [InlineData(true, 30000u, false, 4, 10000u)]
    [InlineData(false, 30000u, false, 3, 10000u)]
    [InlineData(false, 39000u, false, 3, 1000u)]
    [InlineData(false, 39000u, true, 0, 0u)]
    [InlineData(false, 40000u, true, 0, 0u)]
    public void ALongSafeRouteRemainsAvailableForUncoveredDemandOrStaffing(
        bool nearbyDonor, uint defenders, bool staffed, int source, uint soldiers)
    {
        var basis = Logistics(defenders);
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 3 ? s with { X = 11 }
                : s.Id == 4 && !nearbyDonor ? s with { Soldiers = 0, Morale = 0 } : s).ToArray(),
            Officers = basis.Officers.Select(o => staffed && o.State.Id is 7 or 8
                ? o with { State = o.State with { SettlementId = 1 } } : o).ToArray(),
            Military = basis.Military! with
            {
                Places = basis.Military.Places.Select(p => p.Id == 3
                    ? p with { Position = new(57, 7) } : p).ToImmutableArray(),
                Formations = basis.Military.Formations.Select(f => f.Id == 500
                    ? f with { MovementBudget = 1 } : f).ToImmutableArray(),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)((i % 20) switch
                    { 5 => 4, 11 => 3, >= 13 => 2, _ => 1 })).ToImmutableArray()
            }
        };
        var h = new Harness(content);
        var report = h.Run(AiWork.Transport);
        Assert.Equal(source == 0 ? 0 : 1, report.Submitted);
        if (source == 0)
        {
            Assert.Equal(0, report.PathSearches);
            return;
        }
        var command = Assert.IsType<TransportUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(source, command.SettlementId);
        Assert.Equal(soldiers, command.Soldiers);
        Assert.Equal(1, command.DestinationId);
        var world = h.Engine.Snapshot;
        var arrival = new MilitaryArrivalForecast(world, new(content.Military!)).Estimate(world.Units.Single().Id);
        Assert.Equal(ArrivalEstimateStatus.Known, arrival.Status);
        Assert.Equal(!nearbyDonor, arrival.Days > 45);
    }

    [Theory]
    [InlineData(19500u, false)]
    [InlineData(15000u, true)]
    public void MusterSkipsSlowSmallLoadsButChecksAUsefulShipment(uint garrison, bool expected)
    {
        var basis = RearSupply();
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id switch
            {
                1 => s with { Soldiers = garrison },
                2 => s with { Soldiers = 1000 },
                _ => s
            }).ToArray(),
            AiPolicy = basis.AiPolicy with { RecruitmentEnabled = false },
            Military = basis.Military! with
            {
                Formations = basis.Military.Formations.Select(f => f.Id == 500
                    ? f with { MovementBudget = 1 } : f).ToImmutableArray()
            }
        };
        var h = new Harness(content);
        var result = h.Run(AiWork.Attack, 1);
        Assert.Equal(expected, result.PathSearches > 0);
        Assert.Equal(expected, h.Military.Campaigns.Any(c => c.BaseId == 1 && c.Preparing));
    }

    [Theory]
    [InlineData(false, false, false, 0)]
    [InlineData(true, false, false, 1)]
    [InlineData(false, true, false, 1)]
    [InlineData(false, false, true, 1)]
    public void DistantConvoysCheckOtherCorridorsAndStaffingBeforeDiscardingARiskyApproach(
        bool alternate, bool station, bool friendly, int searches)
    {
        var basis = Logistics(25000);
        var map = basis.Military!;
        // The rear donor 3 reaches 1 through 4 and 5. A second route of
        // equal length can avoid 5 through the unbuilt region 6.
        int? Region(int i) => (i % 20) switch
        {
            0 => 2,
            < 4 => 1,
            < 8 => alternate && i < 20 ? 6 : 5,
            < 11 => 4,
            _ => 3
        };
        var content = basis with
        {
            Settlements = [.. basis.Settlements.Select(s => s.Id switch
            {
                3 => s with { X = 16 },
                4 => s with { X = 9, Morale = 0, Soldiers = s.SoldierCapacity },
                2 => s with { X = 0 },
                _ => s
            }), basis.Settlements[0] with { Id = 5, X = 6, Y = 2, OwnerId = friendly ? 1 : 2,
                CorpsId = friendly ? 1 : 2, Soldiers = 50000, Morale = 0 }],
            Officers = basis.Officers.Select(p => !station && p.State.Id is 7 or 8
                ? p with { State = p.State with { SettlementId = 1 } } : p).ToArray(),
            RegionCityIds = new(basis.RegionCityIds) { [5] = 5, [6] = 1 },
            RegionNameKeys = new(basis.RegionNameKeys) { [5] = "pass", [6] = "detour" },
            UnbuiltPlaces = alternate ? [new(6, new(27, 2))] : [],
            Military = map with
            {
                Formations = map.Formations.Select(f => f.Id == 500
                    ? f with { MovementBudget = 1 } : f).ToImmutableArray(),
                Places = [.. map.Places.Select(p => p.Id switch
                {
                    2 => p with { Position = new(2, 7) },
                    3 => p with { Position = new(82, 7) },
                    4 => p with { Position = new(47, 7) },
                    _ => p
                }), new(5, new(32, 12), new(1, 1))],
                RegionIds = Enumerable.Range(0, 60).Select(Region).ToImmutableArray()
            }
        };
        var h = new Harness(content);
        var result = h.Run(AiWork.Transport, 1);
        Assert.Equal(searches, result.PathSearches);
        if (friendly) Assert.Equal(1, Assert.IsType<TransportUnitCommand>(Assert.Single(h.Commands)).DestinationId);
        else Assert.Empty(h.Commands);
    }
}
