using System.Collections.Immutable;
using San9.Application.AI;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Application.Tests;

public sealed partial class OriginalAiMilitaryTests
{
    [Theory]
    [InlineData("alone", true)]
    [InlineData("support", false)]
    [InlineData("late", true)]
    [InlineData("detour", true)]
    [InlineData("new", false)]
    [InlineData("ordered", false)]
    [InlineData("aggressive", false)]
    [InlineData("breach", false)]
    [InlineData("safe-siege", false)]
    [InlineData("full-home", false)]
    [InlineData("nearby", true)]
    public void OnlyStrandedAndBadlyOutmatchedAttacksWithdraw(string scenario, bool shouldReturn)
    {
        var basis = WaveFixture(4, 20420, aggressive: scenario == "aggressive");
        if (scenario == "nearby")
            basis = basis with
            {
                Settlements = [.. basis.Settlements, basis.Settlements[0] with { Id = 3, X = 7, Soldiers = 1000 }],
                RegionCityIds = new(basis.RegionCityIds) { [3] = 1 },
                RegionNameKeys = new(basis.RegionNameKeys) { [3] = "region.3" },
                Military = basis.Military! with
                    { Places = basis.Military.Places.Add(basis.Military.Places[0] with { Id = 3, Position = new(37, 7) }) }
            };
        var content = basis with { Military = basis.Military! with
            { Formations = basis.Military.Formations.Add(basis.Military.Formations[0] with { Id = 600, MovementBudget = 1 }) } };
        var h = new Harness(content, w =>
        {
            var unit = new UnitState(900, 1, new(scenario == "safe-siege" ? 66 : 57, 7), 6767)
            {
                FormationId = 400, CommanderId = 2, CorpsId = 1, ServicePlaceId = 1, Morale = 80, Wounded = 2802,
                Order = new(MilitaryOrderKind.AttackSettlement, null, 2),
                HasEnteredDailyCycle = scenario != "new", CommandedThisXun = scenario == "ordered",
                MemberPositions = FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(2, BattleRank.Middle))
            };
            var support = unit with
            {
                Id = 901, Position = new(47, 7), FormationId = scenario == "late" ? 600 : 400, CommanderId = 3,
                Waypoint = scenario == "detour" ? new(2, 7) : null,
                DepartureDaysRemaining = scenario == "detour" ? 9 : 0,
                Soldiers = 12000, Wounded = 0,
                MemberPositions = FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(3, BattleRank.Middle))
            };
            bool second = scenario is "support" or "late" or "detour";
            return w with
            {
                Settlements = w.Settlements.Select(s => s.Id == 2 && scenario == "breach" ? s with { Durability = 1 }
                    : s.Id == 1 && scenario == "full-home" ? s with { Soldiers = s.SoldierCapacity } : s).ToArray(),
                Officers = w.Officers.Select(p => p.Id == 2 || p.Id == 3 && second
                    ? p with { UnitId = p.Id == 2 ? 900 : 901, SettlementId = null } : p).ToArray(),
                Units = second ? [unit, support] : [unit], Simulation = w.Simulation with { NextUnitId = 902 }
            };
        });
        var before = h.Engine.Snapshot;
        var result = h.Run(OriginalAiWork.Retreat);
        Assert.Equal(shouldReturn ? 1 : 0, result.Submitted);
        if (!shouldReturn)
        {
            StateAssert.Equal(before, h.Engine.Snapshot);
            return;
        }
        var command = Assert.IsType<OrderUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(900, command.UnitId);
        Assert.Equal(MilitaryOrderKind.Return, command.Order.Kind);
        Assert.Equal(scenario == "nearby" ? 3 : 1, command.Order.SettlementId);
        var returning = h.Engine.Snapshot.Units.Single(u => u.Id == 900);
        Assert.Equal(1, returning.ServicePlaceId);
        Assert.Equal(400, returning.FormationId);
        Assert.Equal(6767u, returning.Soldiers);
        Assert.Equal(2802u, returning.Wounded);
    }

    [Fact]
    public void CoveringAnIncomingAttackTakesPriorityOverARecallToTheSameCity()
    {
        var h = new Harness(Fixture(4), w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with
            {
                Settlements = enemy.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 5000 } : s).ToArray(),
                Units = [enemy.Units.Single() with { Position = new(37, 7) }, new(901, 1, new(17, 7), 18000)
                {
                    FormationId = 400, CorpsId = 1, ServicePlaceId = 1, Morale = 100,
                    Order = new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = 900 }
                }],
                Simulation = enemy.Simulation with { NextUnitId = 902 }
            };
        });
        Assert.Equal(0, h.Run(OriginalAiWork.Retreat).Submitted);
        Assert.Empty(h.Commands);
    }
}
