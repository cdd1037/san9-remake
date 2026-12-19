using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests.AI.Military;

public sealed partial class AssaultMilitaryPlannerTests : MilitaryPlannerFixture
{
    private static Harness Reinforcement(uint source, uint siege, bool contact, uint wounded, int terrainCost = 2, bool distant = false)
    {
        var basis = AssaultFixture(0, defenders: 25000);
        var map = basis.Military!;
        if (distant)
            map = map with
            {
                Formations = map.Formations.Select(f => f.Id switch
                {
                    400 => f with { MovementBudget = 50, Combat = new(13, 10, 10, 10, 10), Tactics = new(50, 100, [2], []) },
                    650 => f with { MovementBudget = 80, Tactics = null },
                    700 => f with { MovementBudget = 30 },
                    _ => f
                }).ToImmutableArray()
            };
        return new Harness(basis with { Military = map with { Terrains = map.Terrains.SetItem(0, new(0, terrainCost, null)) } },
            w => w with
            {
                Settlements = w.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = source }
                    : s with { Durability = 500, MaxDurability = 500 }).ToArray(),
                Units = [new(900, 1, new(62, 7), siege)
                {
                    FormationId = 700, NavalFormationId = 800, ServicePlaceId = 1, Morale = 90, Wounded = wounded,
                    HasEnteredDailyCycle = true, Order = new(MilitaryOrderKind.AttackSettlement, null, 2),
                    ContactTarget = contact ? new(2, true) : null, ActiveEngagement = contact, PassiveEngagement = contact
                }],
                Simulation = w.Simulation with { NextUnitId = 901 }
            });
    }

    [Fact]
    public void TheSecondReinforcementCountsBothTheEngagedTowerAndTheNewEscort()
    {
        var h = Reinforcement(40000, 20000, true, 700);
        Assert.Equal(2, h.Run(AiWork.Attack, 2).Submitted);
        var orders = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.Equal([650, 700], orders.Select(c => c.FormationId));
        Assert.True(orders[0].Policies.AttackApproachingEnemies);
        Assert.False(orders[1].Policies.AttackApproachingEnemies);
        Assert.Equal([20000u, 10000u], orders.Select(c => c.Soldiers));
        Assert.All(orders, c => Assert.Equal(0, c.DepartureDelayDays));
    }

    [Theory]
    [InlineData(20000u, 0u, 0)]
    [InlineData(30000u, 20000u, 700)]
    [InlineData(24666u, 14666u, 650)]
    [InlineData(24667u, 14667u, 700)]
    public void EscortShareIncludesTheTeamBeingPlanned(uint source, uint soldiers, int formation)
    {
        var h = Reinforcement(source, 12000, false, 0);
        // An existing siege is only credited at its actual strength.
        Assert.Equal(soldiers > 0 ? 1 : 0, h.Run(AiWork.Attack, 1).Submitted);
        if (soldiers == 0) return;
        var order = h.SingleDeployment();
        Assert.Equal(soldiers, order.Soldiers);
        Assert.Equal(formation, order.FormationId);
    }

    [Theory]
    [InlineData(false, 8000u, 2, 650)]
    [InlineData(true, 0u, 2, 650)]
    [InlineData(true, 8000u, 1, 650)]
    [InlineData(true, 8000u, 2, 700)]
    [InlineData(true, 8000u, 10, 650)] // A delayed tower cannot justify missing a full turn.
    public void PressureOnTheSiegeTeamOnlyAffectsTheRoleDuringAnExposedApproach(
        bool contact, uint wounded, int cost, int formation)
    {
        var h = Reinforcement(30000, 20000, contact, wounded, cost);
        Assert.Equal(1, h.Run(AiWork.Attack, 1).Submitted);
        var order = h.SingleDeployment();
        Assert.Equal(20000u, order.Soldiers);
        Assert.Equal(formation, order.FormationId);
    }

    [Theory]
    [InlineData(20000u, 400)] // The escort's tactics outweigh the fastest formation's small mobility advantage.
    [InlineData(12000u, 650)] // The tower is too late. Use the fastest field alternative.
    public void ALongApproachOnlyPrioritizesSpeedWhenTheAssaultWouldBeLate(uint siege, int formation)
    {
        var h = Reinforcement(30000, siege, false, 0, 55, distant: true);
        Assert.Equal(1, h.Run(AiWork.Attack, 1).Submitted);
        Assert.Equal(formation, h.SingleDeployment().FormationId);
    }
}
