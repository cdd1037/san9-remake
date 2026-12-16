using System.Collections.Immutable;
using San9.Application.AI;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed partial class OriginalAiMilitaryTests
{
    private static ScenarioInitialState OccupationFixture(bool neutral, int waterEnd = 0)
    {
        var basis = AssaultFixture(waterEnd, defenders: 0);
        var target = basis.Settlements[1];
        var map = basis.Military!;
        var content = basis with
        {
            Military = map with
            {
                Formations = map.Formations.Select(f => f.Id switch
                {
                    650 => f with { MovementBudget = 15 },
                    801 => f with { MovementBudget = 8 },
                    _ => f
                }).ToImmutableArray()
            }
        };
        if (!neutral) return content with { Settlements = [basis.Settlements[0], target with { Morale = 0 }] };
        return content with
        {
            Settlements = [basis.Settlements[0], target with { OwnerId = null, CorpsId = null, Morale = 0 },
                target with { Id = 3, X = 17, Soldiers = 60000 }],
            Officers = basis.Officers.Select(o => o.State.Id == 100 ? o with
                { State = o.State with { SettlementId = 3 } } : o).ToArray(),
            RegionCityIds = new(basis.RegionCityIds) { [3] = 3 },
            RegionNameKeys = new(basis.RegionNameKeys) { [3] = "rear" },
            MilitaryCityConnections = [.. basis.MilitaryCityConnections, new(2, 3), new(3, 2)],
            CityConnections = [.. basis.CityConnections, new(2, 3), new(3, 2)],
            Military = content.Military! with
            {
                Places = map.Places.Add(map.Places[1] with { Id = 3, Position = new(87, 7) }),
                RegionIds = map.RegionIds.Select((r, i) => i % 20 >= 16 ? 3 : r).ToImmutableArray()
            }
        };
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    public void UnopposedCityIsTakenByFastMarchWithTheFasterShip(int waterEnd)
    {
        var h = new Harness(OccupationFixture(true, waterEnd));
        Assert.Equal(1, h.Run(OriginalAiWork.Attack, 1).Submitted);
        var command = Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(600, command.FormationId);
        Assert.Equal(800, command.NavalFormationId);
        Assert.Equal(20000u, command.Soldiers);
        Assert.Equal(2, command.Order.SettlementId);
        h.Engine.EndControl(new("player"));
        h.Engine.EndControl(new("ai:2"));
        Assert.Equal(1, h.Engine.AdvanceXun().Snapshot.Settlements.Single(s => s.Id == 2).OwnerId);
    }

    [Theory]
    [InlineData("rival", 650)]
    [InlineData("capacity", 650)]
    [InlineData("cost", 650)]
    [InlineData("unavailable", 650)]
    [InlineData("owned", 650)]
    [InlineData("incoming", 700)]
    [InlineData("late", 650)]
    [InlineData("garrison", 700)]
    public void OccupationAccountsForCompetitionPermissionsAndDefenders(string reason, int expected)
    {
        var basis = OccupationFixture(reason is "rival" or "capacity" or "cost" or "unavailable");
        var map = basis.Military!;
        var content = basis with
        {
            Military = map with { Formations = map.Formations.Select(f => f.Id != 600 ? f : reason switch
            {
                "capacity" => f with { SoldierCapacity = 10000 },
                "cost" => f with { DeploymentCost = 100001 },
                "unavailable" => f with { IsCommon = false },
                _ => f
            }).ToImmutableArray() }
        };
        var h = new Harness(content, w => w with
        {
            Settlements = w.Settlements.Select(s => s.Id == 2 && reason == "garrison" ? s with { Soldiers = 1, Morale = 100 } : s).ToArray(),
            Units = reason is "incoming" or "late" or "rival"
                ? [new(900, 2, new(77, 7), 5000)
                    { ServicePlaceId = reason == "rival" ? 3 : 2, FormationId = 400, NavalFormationId = 800,
                        HasEnteredDailyCycle = true, DepartureDaysRemaining = reason == "late" ? 9 : 0,
                        Order = new(reason == "rival" ? MilitaryOrderKind.AttackSettlement : MilitaryOrderKind.Return, null, 2) }] : [],
            Simulation = w.Simulation with { NextUnitId = 901 }
        });
        Assert.Equal(1, h.Run(OriginalAiWork.Attack, 1).Submitted);
        var command = Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(2, command.Order.SettlementId);
        Assert.Equal(expected, command.FormationId);
        Assert.Equal(20000u, command.Soldiers);
    }

    [Theory]
    [InlineData(true, 600)]
    [InlineData(false, 700)]
    public void EmptyFacilitiesMustBeOccupiableToUseFastMarch(bool canHost, int formation)
    {
        var basis = OccupationFixture(true);
        var h = new Harness(basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 2
                ? s with { Kind = SettlementKind.Facility, CanHostPersons = canHost } : s).ToArray(),
            RegionCityIds = new(basis.RegionCityIds) { [2] = 1 },
            MilitaryCityConnections = [],
            CityConnections = []
        });
        Assert.Equal(1, h.Run(OriginalAiWork.Attack, 1).Submitted);
        var order = Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(2, order.Order.SettlementId);
        Assert.Equal(formation, order.FormationId);
    }

    [Fact]
    public void AnObstacleBeforeAnEmptyCityStillRequiresBreaching()
    {
        var basis = OccupationFixture(true);
        var map = basis.Military!;
        var content = basis with
        {
            Settlements = [.. basis.Settlements, basis.Settlements[0] with
                { Id = 4, Kind = SettlementKind.Facility, X = 7, Soldiers = 0, Morale = 0 }],
            RegionCityIds = new(basis.RegionCityIds) { [4] = 1 },
            RegionNameKeys = new(basis.RegionNameKeys) { [4] = "obstacle" },
            Military = map with
            {
                Places = map.Places.Add(new(4, new(37, 7), new(1, 1)) { FacilityTypeId = 700 }),
                RegionIds = map.RegionIds.Select((r, i) => i % 20 == 7 ? 4 : r).ToImmutableArray()
            },
            OriginalAi = basis.OriginalAi with { Military = basis.OriginalAi.Military with { RouteObstacleFacilityIds = [700] } }
        };
        var h = new Harness(content);
        Assert.Equal(1, h.Run(OriginalAiWork.Attack, 1).Submitted);
        Assert.Equal(750, Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands)).FormationId);

        var world = h.Engine.Snapshot;
        var next = new Harness(content, _ => world with
        {
            Units = world.Units.Select(u => u with { HasEnteredDailyCycle = true, CommandedThisXun = false }).ToArray()
        });
        var state = next.State.WithCampaigns(1, h.Military.Campaigns);
        Assert.Single(state.Campaigns);
        Assert.Equal(0, next.Military.Run(OriginalAiWork.Retreat, 1, state, state.Corps[0]).Submitted);
        Assert.Single(next.Military.Campaigns);
    }

    [Fact]
    public void OccupationDoesNotDelayTheFasterTeamForTheSecondCommander()
    {
        var basis = OccupationFixture(true);
        var map = basis.Military!;
        var h = new Harness(basis with { Military = map with { Formations = map.Formations
            .Select(f => f.Id == 600 ? f with { DeploymentCost = 60000 } : f).ToImmutableArray() } });
        Assert.Equal(2, h.Run(OriginalAiWork.Attack, 2).Submitted);
        var orders = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.Equal([600, 650], orders.Select(c => c.FormationId));
        Assert.All(orders, c => Assert.Equal(0, c.DepartureDelayDays));
    }

    [Fact]
    public void ARequestAgainstAnUndefendedEnemyCityUsesMobileTroops()
    {
        var work = OriginalAiWork.FulfillRequest;
        var h = new Harness(WithFormationRequest(OccupationFixture(false), work), w => WithFormationRequest(w, work));
        Assert.Equal(1, h.Run(work, 1).Submitted);
        Assert.Equal(650, Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands)).FormationId);
    }
}
