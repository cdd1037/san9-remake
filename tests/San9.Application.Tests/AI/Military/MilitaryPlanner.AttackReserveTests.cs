using System.Collections.Immutable;
using San9.Application.AI;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests.AI.Military;

public sealed partial class AssaultMilitaryPlannerTests : MilitaryPlannerFixture
{
    private static ScenarioInitialState AttackReserveFixture(uint enemySoldiers = 60000)
    {
        var content = WaveFixture(12, 20000, personality: 2); // 125% plus the favored group's 25 points.
        return content with
        {
            Settlements = content.Settlements.Select(s => s with { Soldiers = s.Id == 1 ? 60000u : 20000u })
                .Append(content.Settlements[1] with { Id = 3, X = 19, Soldiers = enemySoldiers, Kind = SettlementKind.Facility }).ToArray(),
            RegionCityIds = new(content.RegionCityIds) { [3] = 2 },
            RegionNameKeys = new(content.RegionNameKeys) { [3] = "region.3" },
            Military = content.Military! with { Places = content.Military.Places.Add(new(3, new(97, 7), new(1, 1))) }
        };
    }

    [Theory]
    [InlineData(60, 4, true)]
    [InlineData(100, 0, true)]
    [InlineData(100, 1, true)]
    [InlineData(100, 4, false)]
    public void TheSameDeployableReserveDeterminesWhichAttackWinsAndWhatCanLeave(
        int morale, int staff, bool attack)
    {
        var basis = AttackReserveFixture();
        var enemy = basis.Officers[^1];
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 40211 } :
                s.Id == 3 ? s with { Morale = morale } : s).ToArray(),
            Officers = [.. basis.Officers, .. Enumerable.Range(101, staff).Select(id => enemy with
                { State = enemy.State with { Id = id, SettlementId = 3, Status = OfficerStatus.Serving } })]
        };
        var h = new Harness(content);
        h.Run(AiWork.Attack, 2, AiGroup.Favored);
        if (!attack) { Assert.Empty(h.Commands); return; }
        var orders = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.All(orders, order => Assert.Equal(2, order.Order.SettlementId));
        Assert.Equal(30000, orders.Sum(o => (long)o.Soldiers));
        Assert.Equal(10211u, h.Engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers);
    }

    [Fact]
    public void AnAttackPinsItsOwnTarget()
    {
        var content = Fixture();
        content = content with { Settlements = content.Settlements.Select(s => s with { Soldiers = s.Id == 1 ? 100001u : 60000u }).ToArray() };
        var h = new Harness(content);
        var report = h.Run(AiWork.Attack, 3, AiGroup.Favored);
        Assert.Equal(3, report.Submitted);
        Assert.All(h.Commands.Cast<DeployUnitCommand>(), c => Assert.Equal(2, c.Order.SettlementId));
    }

    [Theory]
    [InlineData(60000u, 0)]
    [InlineData(60001u, 1)]
    public void IncomingPressureAndUnstaffedOutpostsDoNotConsumeTheSameReserveTwice(uint stationed, int expected)
    {
        var content = AttackReserveFixture(20000);
        content = content with { Settlements = content.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = stationed } : s).ToArray() };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with { Units = enemy.Units.Select(u => u with { Soldiers = 30000, HasEnteredDailyCycle = true }).ToImmutableArray() };
        });
        Assert.Equal(expected, h.Run(AiWork.Attack, 1, AiGroup.Favored).Submitted);
    }

    [Fact]
    public void AttackDoesNotUseTheTransportFrontierReserve()
    {
        var content = Fixture();
        content = content with { Settlements = content.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 20000 } : s).ToArray() };
        var h = new Harness(content);
        Assert.Equal(1, h.Run(AiWork.Attack).Submitted);
        Assert.Equal(10000u, h.SingleDeployment().Soldiers);
        Assert.Equal(10000u, h.Engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers);
    }
}
