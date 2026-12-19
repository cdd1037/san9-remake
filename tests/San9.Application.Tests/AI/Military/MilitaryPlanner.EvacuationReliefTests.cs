using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.Tests.AI.Military.MilitaryScenario;

namespace San9.Application.Tests.AI.Military;

public sealed partial class MilitaryPlannerTests
{
    private static UnitState IncomingRelief(int id = 901, int commander = 4) =>
        Column(id, commander, 17, 4000, new(MilitaryOrderKind.Return, null, 1), home: 3);

    private static Harness EvacuationRelief(UnitState relief, UnitState? extra = null, uint? capacity = null,
        Func<GameCommand, bool>? reject = null, ScenarioInitialState? content = null)
    {
        content ??= GarrisonFixture(SupportReliefFixture(4, facility: true));
        return new Harness(content, world =>
        {
            var enemy = EnemyArmy(world).Units.Single() with { Position = new(12, 7), FormationId = 600 };
            var siege = WithUnits(world, extra is null ? [enemy, relief] : [enemy, extra, relief]);
            return siege with
            {
                Settlements = world.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 6000, Durability = 1, MaxDurability = 900 }
                    : s.Id == 3 && capacity is uint space ? s with { SoldierCapacity = space } : s).ToArray()
            };
        }, rejectCommand: reject);
    }

    [Fact]
    public void AConvoyDivertsWithItsCargoAndOriginalStationingInstructions()
    {
        var convoy = IncomingRelief() with
        {
            FormationId = 500, CargoMoney = 850, CargoFood = 2500, Wounded = 300,
            Order = new(MilitaryOrderKind.Transport, null, 1) { StationOfficers = true },
            Waypoint = new(12, 12)
        };
        var h = EvacuationRelief(convoy);
        Assert.Equal(2, h.Run(AiWork.Deploy).Submitted);
        var after = h.Engine.Snapshot.Units.Single(u => u.Id == convoy.Id);
        Assert.Equal(convoy.Order with { SettlementId = 3 }, after.Order);
        Assert.Equal((convoy.Soldiers, convoy.Wounded, convoy.CargoMoney, convoy.CargoFood, convoy.ServicePlaceId),
            (after.Soldiers, after.Wounded, after.CargoMoney, after.CargoFood, after.ServicePlaceId));
        Assert.Null(after.Waypoint);
        Assert.Equal(0, h.Run(AiWork.Deploy).Submitted);
    }

    [Theory]
    [InlineData("engaged", false)]
    [InlineData("distant", true)]
    [InlineData("low-morale", true)]
    [InlineData("return-in-contact", true)]
    public void OnlyAnEffectiveScreenKeepsItsInterceptionDuringEvacuation(string situation, bool divert)
    {
        var unit = IncomingRelief() with
        {
            Position = new(situation == "distant" ? 22 : 13, 7),
            Morale = situation == "low-morale" ? 5 : 85,
            Order = situation == "return-in-contact" ? new(MilitaryOrderKind.Return, null, 1)
                : new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = 900 },
            ContactTarget = situation == "distant" ? null : new(900, false)
        };
        var h = EvacuationRelief(unit);
        Assert.Equal(divert ? 2 : 1, h.Run(AiWork.Deploy).Submitted);
        Assert.Equal(0u, h.Engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers);
        var current = h.Engine.Snapshot.Units.Single(u => u.Id == unit.Id);
        Assert.Equal(divert ? new MilitaryOrder(MilitaryOrderKind.Return, null, 3) : unit.Order, current.Order);
    }

    [Theory]
    [InlineData("player-order")]
    [InlineData("confused")]
    [InlineData("full")]
    [InlineData("rejected-evacuation")]
    [InlineData("exhausted")]
    public void ReliefDiversionsRespectAuthorityCapacityAndActualDeparture(string situation)
    {
        var column = IncomingRelief() with
        {
            CommandedThisXun = situation == "player-order",
            Condition = situation == "confused" ? UnitCondition.Confused : UnitCondition.Normal,
            ConditionDaysRemaining = situation == "confused" ? 3 : 0
        };
        var h = EvacuationRelief(column, capacity: situation == "full" ? 7000u : null,
            reject: command => situation == "rejected-evacuation" && command is DeployUnitCommand);
        h.Run(AiWork.Deploy, situation == "exhausted" ? 1 : 20);
        Assert.Contains(h.Commands, c => c is DeployUnitCommand { SettlementId: 1 });
        Assert.DoesNotContain(h.Commands, c => c is OrderUnitCommand);
        Assert.Equal(column.Order, h.Engine.Snapshot.Units.Single(u => u.Id == column.Id).Order);
    }

    [Fact]
    public void ReliefIsRedirectedByItsOwnCorpsWhenTheGateHasAlreadyStartedEvacuating()
    {
        var basis = GarrisonFixture(SupportReliefFixture(4, facility: true));
        var content = basis with
        {
            Settlements = [.. basis.Settlements, basis.Settlements[2] with { Id = 4, X = 8, CorpsId = 3 }],
            Information = basis.Information with { Corps = [.. basis.Information.Corps, new(3, 1, 4, new(1000, 1000))] },
            Officers = basis.Officers.Select(o => o.State.Id != 4 ? o : o with
                { State = o.State with { Status = OfficerStatus.Governor, SettlementId = 4 } }).ToArray(),
            RegionCityIds = new(basis.RegionCityIds) { [4] = 3 },
            RegionNameKeys = new(basis.RegionNameKeys) { [4] = "four" },
            Military = basis.Military! with
                { Places = basis.Military.Places.Add(basis.Military.Places[2] with { Id = 4, Position = new(42, 7) }) }
        };
        var root = EvacuationRelief(IncomingRelief() with { CorpsId = 3, ServicePlaceId = 4 }, content: content);
        Assert.Equal(1, root.Run(AiWork.Deploy).Submitted);
        Assert.IsType<DeployUnitCommand>(Assert.Single(root.Commands));
        var child = new Harness(content, _ => root.Engine.Snapshot, automaticContext: true, corpsId: 3);
        Assert.Equal(1, child.Run(AiWork.Deploy).Submitted);
        var redirect = Assert.IsType<OrderUnitCommand>(Assert.Single(child.Commands));
        Assert.Equal(901, redirect.UnitId);
        Assert.Equal(4, redirect.Order.SettlementId);
    }

    [Theory]
    [InlineData(false, 901)]
    [InlineData(true, 902)]
    public void OnlyAcceptedDiversionsReserveTheRemainingSpace(bool rejectFirst, int diverted)
    {
        // 1,000 stationed, 6,000 evacuating, space for just one more column.
        var h = EvacuationRelief(IncomingRelief(), IncomingRelief(902, 3) with { Position = new(22, 7) }, 11000,
            command => rejectFirst && command is OrderUnitCommand { UnitId: 901 });
        var result = h.Run(AiWork.Deploy);
        Assert.Equal(2, result.Submitted);
        Assert.Equal(rejectFirst ? 1 : 0, result.Rejected);
        Assert.Equal(diverted, Assert.Single(h.Engine.Snapshot.Units, u =>
            u.Id is 901 or 902 && u.Order?.SettlementId == 3).Id);
    }
}
